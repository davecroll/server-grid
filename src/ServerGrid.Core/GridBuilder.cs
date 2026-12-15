using System.Linq.Expressions;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;

namespace ServerGrid;

/// <summary>
/// Base class for a grid over <typeparamref name="T"/>, one class per grid. Register with
/// <c>services.AddGrid&lt;MyGrid&gt;()</c>; chain <c>.WithMemoryCache()</c> there to serve it from memory.
/// Instances are DI singletons, so constructors may take dependencies.
/// </summary>
/// <example>
/// <code>
/// public sealed class TradesGrid : GridConfiguration&lt;Trade&gt;
/// {
///     public override string Id =&gt; "trades";
///     protected override void Configure(GridBuilder&lt;Trade&gt; grid) =&gt; grid
///         .Title("Trades")
///         .RowKey(t =&gt; t.Id)
///         .Column("trader", t =&gt; t.Trader.Name, c =&gt; c.Groupable().LinkTo(t =&gt; t.Trader.Id, "/traders/{id}"))
///         .Column(t =&gt; t.Notional, c =&gt; c.Format("N2").Aggregations(GridAggFunc.Sum))
///         .FromDbContext&lt;Trade, TradesDb&gt;(db =&gt; db.Trades);
/// }
/// </code>
/// </example>
public abstract class GridConfiguration<T> : IGridConfiguration
{
    public abstract string Id { get; }

    protected abstract void Configure(GridBuilder<T> grid);

    public GridDefinition Build(IServiceProvider services)
    {
        var builder = new GridBuilder<T>(Id);
        Configure(builder);
        return builder.Build(services);
    }
}

/// <summary>Fluent definition of a grid over <typeparamref name="T"/> rows: columns, data source and policies.</summary>
public sealed class GridBuilder<T>
{
    private readonly List<(LambdaExpression Selector, GridColumnBuilder<T> Column)> _columns = [];
    private readonly List<Func<IGridDataSource, GridColumnMap<T>, IServiceProvider, IGridDataSource>> _decorators = [];
    // The source, whether a memory cache may load all of its rows, and how it searches.
    private Func<GridColumnMap<T>, IServiceProvider, (IGridDataSource Source, bool CanLoadAll, SearchKind Search)>? _source;
    private LambdaExpression? _rowKey;
    private string? _title;
    private bool _requiresAuthentication;
    private string? _policy;
    private Func<ClaimsPrincipal, IServiceProvider, string>? _partitionBy;
    private GridLimits _limits = GridLimits.Default;
    private readonly List<GridEnricher> _enrichers = [];

    public GridBuilder(string id) => Id = id;

    public string Id { get; }

    public GridBuilder<T> Title(string title) { _title = title; return this; }

    /// <summary>
    /// The unique row id. Required, and must also be a column: it identifies rows in the front ends and is the final
    /// sort key, so that blocks page in a stable order.
    /// </summary>
    public GridBuilder<T> RowKey<TKey>(Expression<Func<T, TKey>> key) { _rowKey = key; return this; }

    /// <summary>
    /// Adds a column. The key defaults to the camelCased member path (<c>t =&gt; t.TradeDate</c> → <c>tradeDate</c>,
    /// <c>t =&gt; t.Trader.Name</c> → <c>traderName</c>).
    /// </summary>
    public GridBuilder<T> Column<TValue>(Expression<Func<T, TValue>> selector, Action<GridColumnBuilder<T>>? configure = null) =>
        Column(GridKeys.FromExpression(selector) ?? throw new ArgumentException("Computed columns need an explicit key.", nameof(selector)), selector, configure);

    /// <summary>Adds a column with an explicit key, e.g. <c>Column("trader", t =&gt; t.Trader.Name)</c> or a computed expression.</summary>
    public GridBuilder<T> Column<TValue>(string key, Expression<Func<T, TValue>> selector, Action<GridColumnBuilder<T>>? configure = null)
    {
        var column = new GridColumnBuilder<T>(key, typeof(TValue), DefaultHeader(selector, key));
        configure?.Invoke(column);
        _columns.Add((selector, column));
        return this;
    }

    // ---- sources -----------------------------------------------------------------------------------

    /// <summary>
    /// Pushes every operation into an IQueryable that is not EF Core's (for EF Core use <c>FromDbContext</c>, which adds
    /// async queries, case-insensitive LIKE and startup checks). The factory runs per call with the caller's context.
    /// Queries run synchronously, and text filters and search use plain <c>string.Contains</c> and friends, so case
    /// sensitivity is the provider's (a database's collation; case-sensitive in memory): set
    /// <see cref="QueryableGridOptions.StringMatcher"/> to change it, e.g. to <see cref="OrdinalIgnoreCaseMatcher"/> for
    /// objects in memory.
    /// </summary>
    public GridBuilder<T> FromQueryable(Func<GridContext, IQueryable<T>> query, Action<QueryableGridOptions<T>>? configure = null) =>
        FromQueryable(ctx => new QuerySource<T>(query(ctx)), configure);

    /// <summary>As above, with a query that owns a disposable resource (e.g. a DbContext created per call).</summary>
    public GridBuilder<T> FromQueryable(Func<GridContext, QuerySource<T>> query, Action<QueryableGridOptions<T>>? configure = null) =>
        FromQueryable(query, configure, check: null);

    /// <summary>As above; <paramref name="check"/> runs when the grid is built (at startup) to fail early.</summary>
    internal GridBuilder<T> FromQueryable(Func<GridContext, QuerySource<T>> query, Action<QueryableGridOptions<T>>? configure, Action<GridColumnMap<T>, IServiceProvider>? check)
    {
        var options = new QueryableGridOptions<T>();
        configure?.Invoke(options);
        return FromSource((columns, services) =>
        {
            check?.Invoke(columns, services);
            return new QueryableGridDataSource<T>(columns, query, options);
        }, canLoadAll: true, customSearch: options.Search is not null);
    }

    /// <summary>Serves a fixed in-memory collection, used as is.</summary>
    public GridBuilder<T> FromItems(IEnumerable<T> items, Action<InMemoryGridOptions<T>>? configure = null)
    {
        var array = items as T[] ?? items.ToArray();
        var options = Options(configure);
        return Memory(columns => new InMemoryGridDataSource<T>(columns, array, options), options.Search is not null);
    }

    /// <summary>
    /// Serves the rows a loader returns, from memory: the loader runs once per partition (and again every
    /// <see cref="GridCacheOptions.RefreshInterval"/>), and every query is answered from its rows. Use it for data
    /// that is small or slow to query. The rows belong to the grid (equal strings in text columns are shared).
    /// To query a database on every request instead, use <c>FromQueryable</c>, <c>FromDbContext</c> or <c>FromSql</c>.
    /// </summary>
    public GridBuilder<T> FromLoader(Func<GridContext, CancellationToken, Task<IReadOnlyList<T>>> load, Action<InMemoryGridOptions<T>>? configure = null)
    {
        var options = Options(configure);
        return Memory(columns => new InMemoryGridDataSource<T>(columns, load, options), options.Search is not null);
    }

    /// <summary>
    /// Serves the grid from a hand-written adapter (a stored procedure, a REST API, a search engine, ...), created
    /// once with dependency injection. Only the operations it declares in <see cref="GridAdapter{T}.Capabilities"/>
    /// are offered to users. <c>WithMemoryCache()</c> needs <see cref="GridAdapter{T}.CanLoadAll"/>.
    /// </summary>
    public GridBuilder<T> FromAdapter<TAdapter>() where TAdapter : GridAdapter<T> =>
        Adapter(services => ActivatorUtilities.CreateInstance<TAdapter>(services));

    /// <summary>As above, with an adapter instance (one per grid).</summary>
    public GridBuilder<T> FromAdapter(GridAdapter<T> adapter) => Adapter(_ => adapter);

    /// <summary>
    /// Serves pages of rows from a function, for the simplest hand-written sources: no grouping, aggregation or value
    /// lists. The function sees <see cref="GridRowsRequest.QuickSearch"/> only when <paramref name="quickSearch"/> is
    /// true; <paramref name="canLoadAll"/> allows <c>WithMemoryCache()</c> (see <see cref="GridAdapter{T}.CanLoadAll"/>).
    /// </summary>
    public GridBuilder<T> FromPages(
        Func<GridRowsRequest, GridContext, CancellationToken, ValueTask<GridPage<T>>> pages, bool quickSearch = false, bool canLoadAll = false) =>
        Adapter(_ => new PagesAdapter(pages, quickSearch, canLoadAll));

    /// <summary>
    /// Uses any <see cref="IGridDataSource"/>, which answers the whole <see cref="GridQuery"/> itself. Its rows must
    /// be <typeparamref name="T"/> instances. Most hand-written sources are simpler as a <see cref="GridAdapter{T}"/>.
    /// Pass <paramref name="canLoadAll"/> when the source can return every row in one call (<c>EndRow =
    /// int.MaxValue</c>), which <c>WithMemoryCache()</c> needs.
    /// </summary>
    public GridBuilder<T> FromSource(Func<GridColumnMap<T>, IServiceProvider, IGridDataSource> factory, bool canLoadAll = false)
    {
        _source = (columns, services) => (factory(columns, services), canLoadAll, SearchKind.Source);
        return this;
    }

    /// <summary>For built-in database sources: <paramref name="customSearch"/> when the grid's own quick search replaces the default.</summary>
    internal GridBuilder<T> FromSource(Func<GridColumnMap<T>, IServiceProvider, IGridDataSource> factory, bool canLoadAll, bool customSearch)
    {
        _source = (columns, services) => (factory(columns, services), canLoadAll, customSearch ? SearchKind.Custom : SearchKind.Default);
        return this;
    }

    /// <summary>How a source searches: the default "contains" on searchable columns, the grid's own search, or its own logic.</summary>
    private enum SearchKind { Default, Custom, Source }

    private GridBuilder<T> Adapter(Func<IServiceProvider, GridAdapter<T>> create)
    {
        _source = (columns, services) =>
        {
            var adapter = create(services);
            adapter.Attach(columns, Id);
            return (adapter, adapter.CanLoadAll, SearchKind.Source);
        };
        return this;
    }

    private GridBuilder<T> Memory(Func<GridColumnMap<T>, IGridDataSource> create, bool customSearch)
    {
        _source = (columns, _) => (create(columns), false, customSearch ? SearchKind.Custom : SearchKind.Default); // already in memory
        return this;
    }

    private sealed class PagesAdapter(
        Func<GridRowsRequest, GridContext, CancellationToken, ValueTask<GridPage<T>>> pages, bool quickSearch, bool canLoadAll) : GridAdapter<T>
    {
        public override GridCapabilities Capabilities => GridCapabilities.RowsOnly with { QuickSearch = quickSearch };
        public override bool CanLoadAll => canLoadAll;
        protected override ValueTask<GridPage<T>> GetRowsAsync(GridRowsRequest request, GridContext context, CancellationToken cancellationToken) =>
            pages(request, context, cancellationToken);
    }

    private static InMemoryGridOptions<T> Options(Action<InMemoryGridOptions<T>>? configure)
    {
        var options = new InMemoryGridOptions<T>();
        configure?.Invoke(options);
        return options;
    }

    /// <summary>
    /// Adds a value to every row that the source cannot provide, computed by your code for a whole page at once, e.g.
    /// the actions each workflow item allows, asked of a workflow service in one call:
    /// <code>
    /// .Enrich("actions", async (items, context, ct) =&gt;
    /// {
    ///     var workflow = context.Services.GetRequiredService&lt;Workflow&gt;();
    ///     var allowed = await workflow.GetActionsAsync(items.Select(i =&gt; i.Id), context.User, ct);
    ///     return items.Select(i =&gt; allowed[i.Id]);
    /// })
    /// </code>
    /// Return one value per row, in row order; anything JSON can carry. The value travels in each row under
    /// <paramref name="name"/> (React: <c>data.actions</c>; Blazor: <c>grid.Extra&lt;T&gt;(row, "actions")</c>), but it is
    /// not a column: it cannot be sorted, filtered, grouped or searched, and group rows have none. It runs after the
    /// source (and after the memory cache) on every request, never cached, so it may depend on the caller. Resolve
    /// services from <see cref="GridContext.Services"/> (the request's) rather than the configuration's constructor:
    /// they may then be scoped, and may depend on the grids themselves.
    /// </summary>
    /// <remarks>Return <c>items.Select(...)</c>; for a list or an array, give the value type: <c>Enrich&lt;string[]&gt;(...)</c>.</remarks>
    public GridBuilder<T> Enrich<TValue>(string name, Func<IReadOnlyList<T>, GridContext, CancellationToken, Task<IEnumerable<TValue>>> compute)
    {
        _enrichers.Add(new GridEnricher(name, async (rows, context, ct) => Box(await compute(Typed(rows), context, ct))));
        return this;
    }

    /// <summary>As above, computed without awaiting anything.</summary>
    public GridBuilder<T> Enrich<TValue>(string name, Func<IReadOnlyList<T>, GridContext, IEnumerable<TValue>> compute)
    {
        _enrichers.Add(new GridEnricher(name, (rows, context, _) => ValueTask.FromResult(Box(compute(Typed(rows), context)))));
        return this;
    }

    private static IReadOnlyList<T> Typed(IReadOnlyList<object> rows) => rows as IReadOnlyList<T> ?? rows.Cast<T>().ToList();
    private static IReadOnlyList<object?> Box<TValue>(IEnumerable<TValue> values) => values.Select(v => (object?)v).ToList();

    /// <summary>
    /// Wraps the source (logging, latency, ...). Decorators apply in the order added, to the source itself: when the
    /// grid is cached in memory, the cache sits on top of them.
    /// </summary>
    public GridBuilder<T> Decorate(Func<IGridDataSource, GridColumnMap<T>, IServiceProvider, IGridDataSource> decorator)
    {
        _decorators.Add(decorator);
        return this;
    }

    // ---- policies ----------------------------------------------------------------------------------

    /// <summary>Requires a signed-in user and, when <paramref name="policy"/> is given, that the named policy allows them.</summary>
    public GridBuilder<T> RequireAuthorization(string? policy = null)
    {
        if (policy is not null) ArgumentException.ThrowIfNullOrWhiteSpace(policy);
        _requiresAuthentication = true;
        _policy = policy;
        return this;
    }

    /// <summary>
    /// Splits caches by caller, e.g. per tenant when tenants' data lives apart. By default all callers share one
    /// partition: caches are a read model of the data, not per-user state.
    /// </summary>
    /// <remarks>
    /// Partitions are kept for the life of the process, so partition by something bounded (tenant, region), not by
    /// user. Who may see the grid at all is <see cref="RequireAuthorization"/>.
    /// </remarks>
    public GridBuilder<T> PartitionBy(Func<ClaimsPrincipal, IServiceProvider, string> partition) { _partitionBy = partition; return this; }

    /// <summary>Request limits for this grid. Published in the schema, so the front ends size their requests to fit.</summary>
    public GridBuilder<T> Limits(GridLimits limits) { _limits = limits; return this; }

    // ---- build -------------------------------------------------------------------------------------

    public GridDefinition Build(IServiceProvider services)
    {
        if (_columns.Count == 0) throw new InvalidOperationException($"Grid '{Id}' has no columns.");
        if (_source is null) throw new InvalidOperationException($"Grid '{Id}' has no data source (FromQueryable, FromDbContext, FromSql, FromLoader, FromItems, FromAdapter, FromPages or FromSource).");

        if (_rowKey is null) throw new InvalidOperationException($"Grid '{Id}' has no RowKey. Add .RowKey(t => t.Id): a unique column, used to identify rows and to page in a stable order.");
        var rowKey = GridKeys.FromExpression(_rowKey) ?? throw new InvalidOperationException($"Grid '{Id}': RowKey must be a member expression, e.g. t => t.Id.");
        var linqColumns = WithLinkColumns().Select(c => new LinqGridColumn<T>(c.Column.Build(), c.Selector)).ToList();
        var duplicate = linqColumns.GroupBy(c => c.Key).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null) throw new InvalidOperationException($"Grid '{Id}' has two columns with key '{duplicate.Key}'.");
        var map = new GridColumnMap<T>(linqColumns, rowKey);
        ValidateLinks(map);

        var (source, canLoadAll, search) = _source(map, services);
        var sourceCache = source as IGridCacheControl; // decorators wrap it; invalidation must still reach it
        foreach (var decorate in _decorators) source = decorate(source, map, services);

        // Quick search: with the grid's own search the columns' "contains" no longer applies; with the default it needs
        // a searchable column; an adapter or custom source decides through its capabilities.
        var capabilities = source.Capabilities;
        var columnSearch = capabilities.QuickSearch && search != SearchKind.Custom;
        if (search == SearchKind.Default && !linqColumns.Any(c => c.Schema.Searchable && c.IsText))
            capabilities = capabilities with { QuickSearch = false };
        var schema = new GridSchema
        {
            Id = Id,
            Title = _title,
            RowKey = rowKey,
            Columns = linqColumns.Select(c => c.Schema with
            {
                Groupable = c.Schema.Groupable && capabilities.Grouping,
                AggFuncs = capabilities.Aggregation ? c.Schema.AggFuncs : [],
                Searchable = c.Schema.Searchable && columnSearch,
            }).ToList(),
            Capabilities = capabilities,
            Limits = _limits,
        };
        foreach (var column in linqColumns) column.Schema = schema.GetColumn(column.Key);
        ValidateExtras(linqColumns);
        schema = schema with { Extras = _enrichers.Select(e => e.Name).ToList() };

        return new GridDefinition
        {
            Schema = schema,
            DataSource = source,
            CacheControl = sourceCache,
            RowAccessor = new LinqRowAccessor<T>(map),
            RowType = typeof(T),
            PartitionBy = _partitionBy,
            RequiresAuthentication = _requiresAuthentication,
            AuthorizationPolicy = _policy,
            CreateMemoryCache = canLoadAll ? options => InMemoryGridDataSource<T>.Over(source, map, options, sourceCache) : null,
            Enrichers = _enrichers.ToList(),
        };
    }

    /// <summary>An extra travels in the row beside the columns, so its name must be its own.</summary>
    private void ValidateExtras(IReadOnlyList<LinqGridColumn<T>> columns)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var enricher in _enrichers)
        {
            if (columns.FirstOrDefault(c => string.Equals(c.Key, enricher.Name, StringComparison.OrdinalIgnoreCase)) is { } column)
                throw new InvalidOperationException($"Grid '{Id}': Enrich(\"{enricher.Name}\") has the name of column '{column.Key}'. Give the extra a name of its own.");
            if (enricher.Name.StartsWith("__", StringComparison.Ordinal))
                throw new InvalidOperationException($"Grid '{Id}': Enrich(\"{enricher.Name}\"): names starting with \"__\" are reserved.");
            if (!names.Add(enricher.Name))
                throw new InvalidOperationException($"Grid '{Id}' has two extras named '{enricher.Name}'.");
        }
    }

    /// <summary>The configured columns plus an auxiliary column for each <c>LinkTo</c> value that is not already a column.</summary>
    private List<(LambdaExpression Selector, GridColumnBuilder<T> Column)> WithLinkColumns()
    {
        var specs = _columns.ToList();
        foreach (var (_, column) in _columns)
        {
            if (column.LinkValue is not { } value) continue;
            var key = column.LinkValueKey!;
            if (specs.Any(s => s.Column.Key == key)) continue;
            specs.Add((value, new GridColumnBuilder<T>(key, value.ReturnType, key).AsAuxiliary()));
        }
        return specs;
    }

    private void ValidateLinks(GridColumnMap<T> map)
    {
        foreach (var column in map.Columns)
        {
            if (column.Schema.Link is not { } link) continue;
            foreach (Match placeholder in Regex.Matches(link, @"\{([^{}]+)\}"))
                if (!map.Contains(placeholder.Groups[1].Value))
                    throw new InvalidOperationException($"Grid '{Id}': the link of column '{column.Key}' uses '{{{placeholder.Groups[1].Value}}}', which is not a column.");
        }
    }

    private static string DefaultHeader(LambdaExpression selector, string key)
    {
        // A direct member (t => t.TradeDate) is named after the member; a path or expression after its key.
        var name = selector.Body is MemberExpression { Expression: ParameterExpression } m ? m.Member.Name : char.ToUpperInvariant(key[0]) + key[1..];
        return Regex.Replace(name, "(?<=[a-z0-9])(?=[A-Z])", " ");
    }
}

/// <summary>Column options. Defaults are inferred from the CLR type.</summary>
public sealed class GridColumnBuilder<T>
{
    private readonly Type _clrType;
    private string _header;
    private GridDataType _dataType;
    private string? _format;
    private int? _width;
    private bool _hidden;
    private GridPinned? _pinned;
    private bool _sortable = true;
    private bool _filterable = true;
    private bool _groupable;
    private bool _searchable;
    private bool _auxiliary;
    private string? _link;
    private GridAggFunc[] _aggFuncs = [];

    internal GridColumnBuilder(string key, Type clrType, string header)
    {
        Key = key;
        _clrType = clrType;
        _header = header;
        _dataType = InferType(Nullable.GetUnderlyingType(clrType) ?? clrType);
        _searchable = _dataType == GridDataType.Text;
    }

    public string Key { get; }

    internal LambdaExpression? LinkValue { get; private set; }
    internal string? LinkValueKey { get; private set; }

    public GridColumnBuilder<T> Header(string header) { _header = header; return this; }
    public GridColumnBuilder<T> DataType(GridDataType type) { _dataType = type; return this; }
    public GridColumnBuilder<T> Format(string format) { _format = format; return this; }
    public GridColumnBuilder<T> Width(int pixels) { _width = pixels; return this; }
    public GridColumnBuilder<T> Hidden(bool hidden = true) { _hidden = hidden; return this; }
    public GridColumnBuilder<T> Pinned(GridPinned side = GridPinned.Left) { _pinned = side; return this; }
    public GridColumnBuilder<T> Sortable(bool sortable = true) { _sortable = sortable; return this; }
    public GridColumnBuilder<T> Filterable(bool filterable = true) { _filterable = filterable; return this; }
    public GridColumnBuilder<T> Groupable(bool groupable = true) { _groupable = groupable; return this; }

    /// <summary>
    /// Searched by the default quick search, a case-insensitive "contains". Defaults to true for text columns; ignored
    /// for other columns, and for grids with their own quick search.
    /// </summary>
    public GridColumnBuilder<T> Searchable(bool searchable = true) { _searchable = searchable; return this; }

    public GridColumnBuilder<T> Aggregations(params GridAggFunc[] funcs) { _aggFuncs = funcs; return this; }

    /// <summary>
    /// Renders cells as links to <paramref name="template"/>, where <c>{id}</c> is replaced with <paramref name="value"/>
    /// for that row, e.g. <c>LinkTo(t =&gt; t.Trader.Id, "/traders/{id}")</c>. The value travels with each row as an
    /// auxiliary field (<c>traderId</c>) unless it is already a column.
    /// </summary>
    public GridColumnBuilder<T> LinkTo<TValue>(Expression<Func<T, TValue>> value, string template)
    {
        var key = GridKeys.FromExpression(value) ?? throw new ArgumentException("The link value must be a member path, e.g. t => t.Trader.Id.", nameof(value));
        if (!template.Contains("{id}", StringComparison.Ordinal) && !template.Contains("{" + key + "}", StringComparison.Ordinal))
            throw new ArgumentException($"The link template '{template}' has no {{id}} for the value: write e.g. \"/traders/{{id}}\".", nameof(template));
        LinkValue = value;
        LinkValueKey = key;
        _link = template.Replace("{id}", "{" + key + "}", StringComparison.Ordinal);
        return this;
    }

    /// <summary>Renders cells as links. Placeholders are column keys: <c>Link("/trades/{id}")</c>.</summary>
    public GridColumnBuilder<T> Link(string template) { _link = template; return this; }

    internal GridColumnBuilder<T> AsAuxiliary()
    {
        _auxiliary = true;
        _hidden = true;
        _sortable = _filterable = _groupable = _searchable = false;
        _aggFuncs = [];
        return this;
    }

    internal GridColumnSchema Build()
    {
        var nonNullable = Nullable.GetUnderlyingType(_clrType) ?? _clrType;
        return new GridColumnSchema
        {
            Key = Key,
            Header = _header,
            DataType = _dataType,
            ClrType = _clrType,
            Nullable = !_clrType.IsValueType || Nullable.GetUnderlyingType(_clrType) is not null,
            Sortable = _sortable,
            Filterable = _filterable,
            Groupable = _groupable,
            Searchable = _searchable && _dataType == GridDataType.Text && nonNullable == typeof(string),
            AggFuncs = _aggFuncs,
            EnumValues = nonNullable.IsEnum ? Enum.GetNames(nonNullable) : null,
            Format = _format,
            Width = _width,
            Hidden = _hidden,
            Pinned = _pinned,
            Link = _link,
            Auxiliary = _auxiliary,
        };
    }

    private static GridDataType InferType(Type t)
    {
        if (t == typeof(string) || t == typeof(char) || t == typeof(Guid)) return GridDataType.Text;
        if (t == typeof(bool)) return GridDataType.Boolean;
        if (t.IsEnum) return GridDataType.Enum;
        if (t == typeof(DateOnly)) return GridDataType.Date;
        if (t == typeof(DateTime) || t == typeof(DateTimeOffset)) return GridDataType.DateTime;
        if (t == typeof(byte) || t == typeof(sbyte) || t == typeof(short) || t == typeof(ushort) || t == typeof(int) || t == typeof(uint) ||
            t == typeof(long) || t == typeof(ulong) || t == typeof(float) || t == typeof(double) || t == typeof(decimal)) return GridDataType.Number;
        return GridDataType.Other;
    }
}
