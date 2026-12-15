using System.Linq.Expressions;
using Microsoft.Extensions.Caching.Memory;

namespace ServerGrid;

/// <summary>Executes queries. The default runs synchronously; ServerGrid.EntityFrameworkCore supplies EF's async APIs.</summary>
public interface IQueryExecutor
{
    Task<List<TResult>> ToListAsync<TResult>(IQueryable<TResult> query, CancellationToken cancellationToken);
    Task<long> LongCountAsync<TResult>(IQueryable<TResult> query, CancellationToken cancellationToken);
    Task<bool> AnyAsync<TResult>(IQueryable<TResult> query, CancellationToken cancellationToken);
}

internal sealed class SyncQueryExecutor : IQueryExecutor
{
    public static SyncQueryExecutor Instance { get; } = new();
    public Task<List<TResult>> ToListAsync<TResult>(IQueryable<TResult> query, CancellationToken cancellationToken) => Task.FromResult(query.ToList());
    public Task<long> LongCountAsync<TResult>(IQueryable<TResult> query, CancellationToken cancellationToken) => Task.FromResult(query.LongCount());
    public Task<bool> AnyAsync<TResult>(IQueryable<TResult> query, CancellationToken cancellationToken) => Task.FromResult(query.Any());
}

/// <summary>
/// A query plus whatever owns it (e.g. a DbContext created for this call), disposed when the call completes.
/// Lets sources create short-lived contexts per call, which is required for Blazor Server where a circuit
/// may issue concurrent grid requests.
/// </summary>
public sealed class QuerySource<T>(IQueryable<T> query, IAsyncDisposable? owner = null) : IAsyncDisposable
{
    public IQueryable<T> Query { get; } = query;
    public ValueTask DisposeAsync() => owner?.DisposeAsync() ?? ValueTask.CompletedTask;
}

public class QueryableGridOptions
{
    public IQueryExecutor Executor { get; set; } = SyncQueryExecutor.Instance;

    /// <summary>
    /// How text filters and the default quick search compare: plain <c>string.Contains</c> and friends by default, so
    /// case sensitivity is the provider's. <c>FromDbContext</c> uses a case-insensitive LIKE (see <c>UseLike</c>).
    /// </summary>
    public IStringMatcher StringMatcher { get; set; } = ProviderStringMatcher.Instance;

    /// <summary>
    /// How long row counts and group lists are cached per (partition, filter). Block requests for the same view then
    /// skip the COUNT(*) / GROUP BY. Zero disables caching.
    /// </summary>
    public TimeSpan ResultCacheDuration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Distinct values scanned when a value-list search cannot be pushed to the provider (non-text columns).</summary>
    public int MaxValuesScan { get; set; } = 100_000;

    public GridCapabilities Capabilities { get; set; } = GridCapabilities.All;
}

/// <summary>Options for an <see cref="IQueryable{T}"/> source, including the grid's own quick search.</summary>
public sealed class QueryableGridOptions<T> : QueryableGridOptions
{
    internal GridSearch<T>? Search { get; private set; }

    /// <summary>
    /// The grid's quick search, replacing the default ("contains" on every searchable text column). The
    /// expressions run in the database, so they may use database functions, e.g. Postgres trigram similarity:
    /// <code>
    /// o.QuickSearch(
    ///     match: (t, term) =&gt; EF.Functions.TrigramsAreWordSimilar(term, t.Trader.Name),
    ///     rank:  (t, term) =&gt; EF.Functions.TrigramsWordSimilarity(term, t.Trader.Name))
    /// </code>
    /// With <paramref name="rank"/>, a search the user has not sorted returns the best matches first. The term is
    /// sent as a parameter, trimmed.
    /// </summary>
    public QueryableGridOptions<T> QuickSearch(Expression<Func<T, string, bool>> match, Expression<Func<T, string, double>>? rank = null)
    {
        Search = new GridSearch<T>(match, rank);
        return this;
    }
}

/// <summary>
/// Pushes filtering, sorting, paging, grouping, aggregation and value lists into an <see cref="IQueryable{T}"/>
/// provider. Nothing is materialised beyond the requested block (and the group list at group levels).
/// </summary>
internal sealed class QueryableGridDataSource<T> : IGridDataSource, IGridCacheControl
{
    private readonly Func<GridContext, QuerySource<T>> _query;
    private readonly QueryableGridOptions _options;
    private readonly GridExpressionBuilder<T> _builder;
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 10_000 });

    public QueryableGridDataSource(GridColumnMap<T> columns, Func<GridContext, QuerySource<T>> query, QueryableGridOptions? options = null)
    {
        Columns = columns;
        _query = query;
        _options = options ?? new QueryableGridOptions();
        _builder = new GridExpressionBuilder<T>(columns, _options.StringMatcher, ExpressionTarget.Provider, (_options as QueryableGridOptions<T>)?.Search);
    }

    public QueryableGridDataSource(GridColumnMap<T> columns, Func<GridContext, IQueryable<T>> query, QueryableGridOptions? options = null)
        : this(columns, ctx => new QuerySource<T>(query(ctx)), options) { }

    public GridColumnMap<T> Columns { get; }
    public GridCapabilities Capabilities => _options.Capabilities;

    public async ValueTask<GridRowsResult> GetRowsAsync(GridQuery query, GridContext context, CancellationToken cancellationToken)
    {
        await using var source = _query(context);
        var filtered = Where(source.Query, query.EffectiveFilter(), query.QuickSearch);
        var executor = _options.Executor;

        if (query.IsGroupLevel)
        {
            var groupColumn = Columns[query.GroupColumn!];
            var aggregates = query.Aggregates.Select(a => (Columns[a.Column], a.Func)).ToList();
            var key = $"g|{context.Partition}|{query.ViewKey()}|{query.AggregatesKey()}";
            var groups = await Cached(key, async () =>
            {
                var rows = await executor.ToListAsync(GridGrouping.BuildGroupQuery(filtered, groupColumn, aggregates), cancellationToken);
                return GridGrouping.FromProjection(rows, groupColumn, aggregates);
            });
            return GridGrouping.Page(groups, query);
        }

        long? count = query.IncludeRowCount
            ? await Cached($"c|{context.Partition}|{query.ViewKey()}", () => executor.LongCountAsync(filtered, cancellationToken))
            : null;
        if (query.Count == 0) return GridRowsResult.FromRows([], count);

        var ordered = _builder.ApplySort(filtered, query.Sort, rowKeyTieBreaker: true, quickSearch: query.QuickSearch);
        var page = Project(ordered.Skip(query.StartRow).Take(query.Count), query.Select);
        var items = await executor.ToListAsync(page, cancellationToken);
        return GridRowsResult.FromRows(items.Cast<object>().ToList(), count);
    }

    public async ValueTask<GridValuesResult> GetValuesAsync(GridValuesQuery query, GridContext context, CancellationToken cancellationToken)
    {
        await using var source = _query(context);
        var column = Columns[query.Column];
        var filtered = Where(source.Query, query.EffectiveFilter(), query.QuickSearch);
        var executor = _options.Executor;

        // Blanks: a separate EXISTS so NULL ordering (first or last, per database) cannot hide them behind the limit.
        var blankPredicate = _builder.BuildPredicate(new ConditionFilter(column.Key, FilterOperator.IsEmpty), null)!;
        var hasBlanks = column.IsNullable && await executor.AnyAsync(filtered.Where(blankPredicate), cancellationToken);

        var nonBlank = filtered.Where(_builder.BuildPredicate(new ConditionFilter(column.Key, FilterOperator.IsNotEmpty), null) ?? (_ => true));
        if (query.Search is not null && column.IsText)
            nonBlank = nonBlank.Where(_builder.BuildPredicate(new ConditionFilter(column.Key, FilterOperator.Contains, query.Search), null)!);

        var distinct = DistinctValues(nonBlank, column);
        if (query.Search is not null && !column.IsText)
        {
            // Search on the formatted value cannot be translated: scan the distinct values in memory.
            var all = await executor.ToListAsync(distinct.Take(_options.MaxValuesScan), cancellationToken);
            var matches = all.Where(v => GridFormatting.Format(v, column.Schema.Format).Contains(query.Search, StringComparison.OrdinalIgnoreCase)).ToList();
            return new GridValuesResult(matches.Take(query.Limit).ToList(), hasBlanks && "(Blanks)".Contains(query.Search, StringComparison.OrdinalIgnoreCase), matches.Count > query.Limit);
        }

        var values = await executor.ToListAsync(distinct.Take(query.Limit + 1), cancellationToken);
        var truncated = values.Count > query.Limit;
        if (truncated) values.RemoveAt(values.Count - 1);
        return new GridValuesResult(values, hasBlanks && query.Search is null, truncated);
    }

    public void Invalidate(string? partition = null) => _cache.Clear();

    private IQueryable<T> Where(IQueryable<T> source, GridFilter? filter, string? quickSearch) =>
        _builder.BuildPredicate(filter, quickSearch) is { } predicate ? source.Where(predicate) : source;

    /// <summary><c>source.Select(selector).Distinct().OrderBy(v =&gt; v)</c> boxed to object, built by name for any value type.</summary>
    private static IQueryable<object> DistinctValues(IQueryable<T> source, LinqGridColumn<T> column)
    {
        var type = column.ValueType;
        var select = Expression.Call(typeof(Queryable), nameof(Queryable.Select), [typeof(T), type], source.Expression, Expression.Quote(column.Selector));
        var distinct = Expression.Call(typeof(Queryable), nameof(Queryable.Distinct), [type], select);
        var v = Expression.Parameter(type, "v");
        var order = Expression.Call(typeof(Queryable), nameof(Queryable.OrderBy), [type, type], distinct, Expression.Quote(Expression.Lambda(v, v)));
        var boxed = Expression.Call(typeof(Queryable), nameof(Queryable.Select), [type, typeof(object)], order,
            Expression.Quote(Expression.Lambda(Expression.Convert(v, typeof(object)), v)));
        return source.Provider.CreateQuery<object>(boxed);
    }

    /// <summary>
    /// Projects rows with a member-init (<c>new T { A = x.A, Trader = x.Trader, ... }</c>) assigning the members the
    /// columns read: the selected columns (<see cref="GridQuery.Select"/>) plus the row key, or every column. This
    /// loads navigations a column reads through (EF Core joins them) and leaves out members no requested column needs.
    /// Falls back to the unprojected rows when <typeparamref name="T"/> cannot be projected (see
    /// <see cref="WhyNotProjectable"/>); EF grids that need the projection refuse to build instead.
    /// </summary>
    private IQueryable<T> Project(IQueryable<T> source, IReadOnlyList<string>? select)
    {
        if (typeof(T).GetConstructor(Type.EmptyTypes) is null) return source;
        var columns = select is null
            ? Columns.Columns
            : select.Append(Columns.RowKey.Key).Distinct().Select(k => Columns[k]).ToList();
        var members = columns.SelectMany(c => c.RootMembers).Distinct().ToList();
        if (members.Count == 0 || !members.All(Assignable)) return source;

        var x = Expression.Parameter(typeof(T), "x");
        var init = Expression.MemberInit(Expression.New(typeof(T)), members.Select(m => Expression.Bind(m, Expression.MakeMemberAccess(x, m))));
        return source.Select(Expression.Lambda<Func<T, T>>(init, x));
    }

    /// <summary>
    /// Why rows cannot be projected to load the related objects the columns read through, or null when they can (or
    /// no column needs it). Without the projection, a query provider that does not load navigations by itself (EF
    /// Core) would leave those columns blank. <paramref name="related"/> says which types are loaded only that way
    /// (EF: entity types, but not owned or complex types, which come with their row).
    /// </summary>
    internal static string? WhyNotProjectable(GridColumnMap<T> columns, Func<Type, bool> related)
    {
        var through = columns.Columns.FirstOrDefault(c => c.ReadsThrough(related));
        if (through is null) return null;
        if (typeof(T).GetConstructor(Type.EmptyTypes) is null)
            return $"column '{through.Key}' reads a related object, which is loaded by projecting into a new {typeof(T).Name}, but {typeof(T).Name} has no parameterless constructor";
        var fixedMember = columns.Columns.SelectMany(c => c.RootMembers).FirstOrDefault(m => !Assignable(m));
        return fixedMember is null ? null
            : $"column '{through.Key}' reads a related object, which is loaded by projecting into a new {typeof(T).Name}, but {typeof(T).Name}.{fixedMember.Name} cannot be set (make it settable or init-only)";
    }

    private static bool Assignable(System.Reflection.MemberInfo member) =>
        member is System.Reflection.PropertyInfo { CanWrite: true } or System.Reflection.FieldInfo { IsInitOnly: false };

    private async Task<TValue> Cached<TValue>(string key, Func<Task<TValue>> factory)
    {
        if (_options.ResultCacheDuration <= TimeSpan.Zero) return await factory();
        if (_cache.TryGetValue(key, out TValue? hit)) return hit!;
        var value = await factory();
        _cache.Set(key, value, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = _options.ResultCacheDuration, Size = 1 });
        return value;
    }
}
