using System.Linq.Expressions;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;

namespace ServerGrid.Linq;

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
///         .FromQueryable(ctx =&gt; ...);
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
    // The source, and whether a memory cache may load all of its rows.
    private Func<GridColumnMap<T>, IServiceProvider, (IGridDataSource Source, bool Cacheable)>? _source;
    private LambdaExpression? _rowKey;
    private GridSearch<T>? _search;
    private string? _title;
    private string? _policy;
    private Func<ClaimsPrincipal, IServiceProvider, string>? _partitionBy;
    private GridLimits _limits = GridLimits.Default;

    public GridBuilder(string id) => Id = id;

    public string Id { get; }

    public GridBuilder<T> Title(string title) { _title = title; return this; }

    /// <summary>The unique row id. Must also be a column. Used for row identity, stable paging and loading rows by key.</summary>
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

    /// <summary>
    /// Adds to quick search: rows matching <paramref name="match"/> are found as well as those where a quick-searchable
    /// column contains the term. With <paramref name="rank"/>, a search with no sort returns the best matches first.
    /// The expressions run where the grid's queries run: for <c>FromQueryable</c>/<c>FromDbContext</c> in the database,
    /// so they may use database functions, e.g. Postgres trigram similarity:
    /// <code>
    /// .QuickSearch(
    ///     term =&gt; t =&gt; EF.Functions.TrigramsAreWordSimilar(term, t.Trader.Name),
    ///     term =&gt; t =&gt; EF.Functions.TrigramsWordSimilarity(term, t.Trader.Name))
    /// </code>
    /// A memory cache sends quick searches to the source, so this works with <c>WithMemoryCache</c> too. For an
    /// in-memory grid (<c>FromLoader</c>, <c>FromItems</c>) the expressions are compiled and must run in .NET.
    /// </summary>
    public GridBuilder<T> QuickSearch(Func<string, Expression<Func<T, bool>>> match, Func<string, Expression<Func<T, double>>>? rank = null)
    {
        _search = new GridSearch<T> { Match = match, Rank = rank };
        return this;
    }

    // ---- sources -----------------------------------------------------------------------------------

    /// <summary>Pushes every operation into an IQueryable (EF Core, etc.). The factory runs per call with the caller's context.</summary>
    public GridBuilder<T> FromQueryable(Func<GridContext, IQueryable<T>> query, Action<QueryableGridOptions>? configure = null) =>
        FromQueryable(ctx => new QuerySource<T>(query(ctx)), configure);

    /// <summary>As above, with a query that owns a disposable resource (e.g. a DbContext created per call).</summary>
    public GridBuilder<T> FromQueryable(Func<GridContext, QuerySource<T>> query, Action<QueryableGridOptions>? configure = null)
    {
        var options = new QueryableGridOptions();
        configure?.Invoke(options);
        return FromSource((columns, _) => new QueryableGridDataSource<T>(columns, query, options), cacheable: true);
    }

    /// <summary>Serves a fixed in-memory collection, used as is.</summary>
    public GridBuilder<T> FromItems(IEnumerable<T> items, Action<InMemoryGridOptions>? configure = null)
    {
        var array = items as T[] ?? items.ToArray();
        return Memory(columns => new InMemoryGridDataSource<T>(columns, array, Options(configure)));
    }

    /// <summary>
    /// Serves the rows a loader returns, from memory: the loader runs once per partition (and again every
    /// <see cref="GridCacheOptions.RefreshInterval"/>), and every query is answered from its rows. Use it for data
    /// that is small or slow to query. The rows belong to the grid (equal strings in text columns are shared).
    /// To query a database on every request instead, use <c>FromQueryable</c>, <c>FromDbContext</c> or <c>FromSql</c>.
    /// </summary>
    public GridBuilder<T> FromLoader(Func<GridContext, CancellationToken, Task<IReadOnlyList<T>>> load, Action<InMemoryGridOptions>? configure = null) =>
        Memory(columns => new InMemoryGridDataSource<T>(columns, load, Options(configure)));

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
    /// Serves flat rows from a function, for the simplest hand-written sources: no grouping, aggregation or value
    /// lists. The function sees <see cref="GridRowsRequest.QuickSearch"/> only when <paramref name="quickSearch"/> is
    /// true; <paramref name="canLoadAll"/> allows <c>WithMemoryCache()</c> (see <see cref="GridAdapter{T}.CanLoadAll"/>).
    /// </summary>
    public GridBuilder<T> FromRows(
        Func<GridRowsRequest, GridContext, CancellationToken, ValueTask<GridPage<T>>> rows, bool quickSearch = false, bool canLoadAll = false) =>
        Adapter(_ => new RowsAdapter(rows, quickSearch, canLoadAll));

    /// <summary>
    /// Uses any <see cref="IGridDataSource"/>, which answers the whole <see cref="GridQuery"/> itself. Its rows must
    /// be <typeparamref name="T"/> instances. Most hand-written sources are simpler as a <see cref="GridAdapter{T}"/>.
    /// Pass <paramref name="cacheable"/> when the source can return every row in one call (<c>EndRow =
    /// int.MaxValue</c>), which <c>WithMemoryCache()</c> needs.
    /// </summary>
    public GridBuilder<T> FromSource(Func<GridColumnMap<T>, IServiceProvider, IGridDataSource> factory, bool cacheable = false)
    {
        _source = (columns, services) => (factory(columns, services), cacheable);
        return this;
    }

    private GridBuilder<T> Adapter(Func<IServiceProvider, GridAdapter<T>> create)
    {
        _source = (columns, services) =>
        {
            var adapter = create(services);
            adapter.Attach(columns, Id);
            return (adapter, adapter.CanLoadAll);
        };
        return this;
    }

    private GridBuilder<T> Memory(Func<GridColumnMap<T>, IGridDataSource> create)
    {
        _source = (columns, _) => (create(columns), false); // already in memory
        return this;
    }

    private sealed class RowsAdapter(
        Func<GridRowsRequest, GridContext, CancellationToken, ValueTask<GridPage<T>>> rows, bool quickSearch, bool canLoadAll) : GridAdapter<T>
    {
        public override GridCapabilities Capabilities => GridCapabilities.RowsOnly with { QuickSearch = quickSearch };
        public override bool CanLoadAll => canLoadAll;
        protected override ValueTask<GridPage<T>> GetRowsAsync(GridRowsRequest request, GridContext context, CancellationToken cancellationToken) =>
            rows(request, context, cancellationToken);
    }

    private static InMemoryGridOptions Options(Action<InMemoryGridOptions>? configure)
    {
        var options = new InMemoryGridOptions();
        configure?.Invoke(options);
        return options;
    }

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

    /// <summary>Requires an authenticated user, or a named authorization policy.</summary>
    public GridBuilder<T> RequireAuthorization(string? policy = null) { _policy = policy ?? ""; return this; }

    /// <summary>
    /// Splits caches by caller, e.g. per tenant when tenants' data lives apart. By default all callers share one
    /// partition: caches are a read model of the data, not per-user state.
    /// </summary>
    /// <remarks>
    /// Partitions are kept for the life of the process, so partition by something bounded (tenant, region), not by
    /// user. Who may see the grid at all is <see cref="RequireAuthorization"/>.
    /// </remarks>
    public GridBuilder<T> PartitionBy(Func<ClaimsPrincipal, IServiceProvider, string> partition) { _partitionBy = partition; return this; }

    public GridBuilder<T> Limits(GridLimits limits) { _limits = limits; return this; }

    // ---- build -------------------------------------------------------------------------------------

    public GridDefinition Build(IServiceProvider services)
    {
        if (_columns.Count == 0) throw new InvalidOperationException($"Grid '{Id}' has no columns.");
        if (_source is null) throw new InvalidOperationException($"Grid '{Id}' has no data source (FromQueryable, FromDbContext, FromSql, FromLoader, FromItems, FromAdapter, FromRows or FromSource).");

        var rowKey = _rowKey is null ? null : GridKeys.FromExpression(_rowKey) ?? throw new InvalidOperationException("RowKey must be a member expression.");
        var linqColumns = WithLinkColumns().Select(c => new LinqGridColumn<T>(c.Column.Build(), c.Selector)).ToList();
        var duplicate = linqColumns.GroupBy(c => c.Key).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null) throw new InvalidOperationException($"Grid '{Id}' has two columns with key '{duplicate.Key}'.");
        var map = new GridColumnMap<T>(linqColumns, rowKey) { Search = _search };
        ValidateLinks(map);

        var (source, cacheable) = _source(map, services);
        foreach (var decorate in _decorators) source = decorate(source, map, services);

        var capabilities = source.Capabilities;
        var schema = new GridSchema
        {
            Id = Id,
            Title = _title,
            RowKey = rowKey,
            Columns = linqColumns.Select(c => c.Schema with
            {
                Groupable = c.Schema.Groupable && capabilities.Grouping,
                AggFuncs = capabilities.Aggregation ? c.Schema.AggFuncs : [],
                QuickSearch = c.Schema.QuickSearch && capabilities.QuickSearch,
            }).ToList(),
            Capabilities = capabilities,
        };
        foreach (var column in linqColumns) column.Schema = schema.GetColumn(column.Key);

        return new GridDefinition
        {
            Schema = schema,
            DataSource = source,
            RowAccessor = new LinqRowAccessor<T>(map),
            RowType = typeof(T),
            PartitionBy = _partitionBy,
            AuthorizationPolicy = _policy,
            Limits = _limits,
            CreateMemoryCache = cacheable ? options => InMemoryGridDataSource<T>.Over(source, map, options) : null,
        };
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
    private bool _quickSearch;
    private bool _auxiliary;
    private string? _link;
    private GridAggFunc[] _aggFuncs = [];

    internal GridColumnBuilder(string key, Type clrType, string header)
    {
        Key = key;
        _clrType = clrType;
        _header = header;
        _dataType = InferType(Nullable.GetUnderlyingType(clrType) ?? clrType);
        _quickSearch = _dataType == GridDataType.Text;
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

    /// <summary>Include in quick search. Defaults to true for text columns; ignored for non-text columns.</summary>
    public GridColumnBuilder<T> QuickSearch(bool include = true) { _quickSearch = include; return this; }

    public GridColumnBuilder<T> Aggregations(params GridAggFunc[] funcs) { _aggFuncs = funcs; return this; }

    /// <summary>
    /// Renders cells as links to <paramref name="template"/>, where <c>{id}</c> is replaced with <paramref name="value"/>
    /// for that row, e.g. <c>LinkTo(t =&gt; t.Trader.Id, "/traders/{id}")</c>. The value travels with each row as an
    /// auxiliary field (<c>traderId</c>) unless it is already a column.
    /// </summary>
    public GridColumnBuilder<T> LinkTo<TValue>(Expression<Func<T, TValue>> value, string template)
    {
        var key = GridKeys.FromExpression(value) ?? throw new ArgumentException("The link value must be a member path, e.g. t => t.Trader.Id.", nameof(value));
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
        _sortable = _filterable = _groupable = _quickSearch = false;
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
            QuickSearch = _quickSearch && _dataType == GridDataType.Text && nonNullable == typeof(string),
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
