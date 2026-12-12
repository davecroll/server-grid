using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ServerGrid.Linq;

/// <summary>Settings for a grid served from memory.</summary>
public class InMemoryGridOptions : GridCacheOptions
{
    /// <summary>Comparer for sorting text columns. Ordinal is far faster than culture-aware comparison on large sets.</summary>
    public IComparer<string> StringSortComparer { get; set; } = StringComparer.OrdinalIgnoreCase;

    internal static InMemoryGridOptions From(GridCacheOptions options) => options as InMemoryGridOptions ?? new()
    {
        RefreshInterval = options.RefreshInterval,
        MaxCachedViews = options.MaxCachedViews,
    };
}

/// <summary>Settings for a grid over <typeparamref name="T"/> served from memory, including its own quick search.</summary>
public sealed class InMemoryGridOptions<T> : InMemoryGridOptions
{
    internal GridSearch<T>? Search { get; private set; }

    /// <summary>
    /// The grid's quick search, replacing the default ("contains" on every quick-searchable text column). The
    /// expressions are compiled and run in .NET. With <paramref name="rank"/>, a search the user has not sorted
    /// returns the best matches first.
    /// </summary>
    public InMemoryGridOptions<T> QuickSearch(System.Linq.Expressions.Expression<Func<T, string, bool>> match, System.Linq.Expressions.Expression<Func<T, string, double>>? rank = null)
    {
        Search = new GridSearch<T>(match, rank);
        return this;
    }
}

/// <summary>
/// Serves a grid from memory. Data comes from a loader, run once per cache partition (shared by all callers unless
/// the grid partitions by tenant) in its own DI scope, and refreshed in the background. Filtered/sorted views and
/// group lists are cached, so scrolling is an array slice. As a memory cache over another source, quick searches
/// are sent to that source instead, so search behaves the same with or without the cache.
/// <para>
/// Loads are logged (category <c>ServerGrid.MemoryCache</c>). If a background refresh fails, the previous data keeps
/// being served, the failure is logged as an error, and the refresh is retried no sooner than
/// <see cref="RetryAfterFailure"/> later.
/// </para>
/// </summary>
public sealed class InMemoryGridDataSource<T> : IGridDataSource, IGridCacheControl
{
    private readonly Func<GridContext, CancellationToken, Task<IReadOnlyList<T>>> _loader;
    private readonly InMemoryGridOptions _options;
    private readonly StringSharing<T>? _strings;
    private readonly IGridDataSource? _searchSource;
    private IGridCacheControl? _sourceCache;
    private readonly ConcurrentDictionary<string, Partition> _partitions = new();

    /// <summary>Serves the rows <paramref name="loader"/> returns. The rows belong to the grid: equal strings in text columns are shared.</summary>
    public InMemoryGridDataSource(GridColumnMap<T> columns, Func<GridContext, CancellationToken, Task<IReadOnlyList<T>>> loader, InMemoryGridOptions? options = null)
        : this(columns, loader, options, shareStrings: true, searchSource: null) { }

    /// <summary>Serves a fixed collection, used as is.</summary>
    public InMemoryGridDataSource(GridColumnMap<T> columns, IEnumerable<T> items, InMemoryGridOptions? options = null)
        : this(columns, (_, _) => Task.FromResult<IReadOnlyList<T>>(items as T[] ?? items.ToArray()), options, shareStrings: false, searchSource: null) { }

    /// <summary>A memory cache over <paramref name="source"/>: every row is loaded from it once; quick searches go to it.</summary>
    public static InMemoryGridDataSource<T> Over(IGridDataSource source, GridColumnMap<T> columns, GridCacheOptions? options = null) =>
        Over(source, columns, options, source as IGridCacheControl);

    /// <summary>As above; <paramref name="sourceCache"/> is the source's own cache (under any decorators), invalidated with this one.</summary>
    internal static InMemoryGridDataSource<T> Over(IGridDataSource source, GridColumnMap<T> columns, GridCacheOptions? options, IGridCacheControl? sourceCache)
    {
        async Task<IReadOnlyList<T>> LoadAll(GridContext context, CancellationToken cancellationToken)
        {
            var all = await source.GetRowsAsync(new GridQuery { StartRow = 0, EndRow = int.MaxValue, IncludeRowCount = false }, context, cancellationToken);
            return (all.Rows ?? []).Cast<T>().ToArray();
        }
        return new InMemoryGridDataSource<T>(columns, LoadAll, InMemoryGridOptions.From(options ?? new GridCacheOptions()), shareStrings: true, searchSource: source)
        {
            _sourceCache = sourceCache,
        };
    }

    private InMemoryGridDataSource(GridColumnMap<T> columns, Func<GridContext, CancellationToken, Task<IReadOnlyList<T>>> loader,
        InMemoryGridOptions? options, bool shareStrings, IGridDataSource? searchSource)
    {
        Columns = columns;
        _loader = loader;
        _options = options ?? new InMemoryGridOptions();
        _strings = shareStrings ? new StringSharing<T>(columns) : null;
        _searchSource = searchSource;
    }

    /// <summary>The shortest wait before a failed background refresh is tried again.</summary>
    public static TimeSpan RetryAfterFailure { get; } = TimeSpan.FromSeconds(30);

    public GridColumnMap<T> Columns { get; }
    public GridCapabilities Capabilities => GridCapabilities.All;

    public async ValueTask<GridRowsResult> GetRowsAsync(GridQuery query, GridContext context, CancellationToken cancellationToken)
    {
        if (query.QuickSearch is not null && _searchSource is not null)
            return await _searchSource.GetRowsAsync(query, context, cancellationToken);
        var engine = await GetEngineAsync(context, cancellationToken);
        return await engine.GetRowsAsync(query, cancellationToken);
    }

    public async ValueTask<GridValuesResult> GetValuesAsync(GridValuesQuery query, GridContext context, CancellationToken cancellationToken)
    {
        if (query.QuickSearch is not null && _searchSource is not null)
            return await _searchSource.GetValuesAsync(query, context, cancellationToken);
        var engine = await GetEngineAsync(context, cancellationToken);
        return await engine.GetValuesAsync(query, cancellationToken);
    }

    public void Invalidate(string? partition = null)
    {
        if (partition is null) _partitions.Clear();
        else _partitions.TryRemove(partition, out _);
        _sourceCache?.Invalidate(partition);
    }

    /// <summary>The engine for the caller's partition, loading or refreshing data as needed.</summary>
    internal async Task<InMemoryGridEngine<T>> GetEngineAsync(GridContext context, CancellationToken cancellationToken)
    {
        var partition = _partitions.GetOrAdd(context.Partition, _ => new Partition());
        var current = partition.Current;
        if (current is not null)
        {
            var now = DateTimeOffset.UtcNow;
            if (_options.RefreshInterval is { } interval && now - current.LoadedAt > interval && now >= partition.RetryAt)
                _ = partition.StartLoad(Loader(context, refresh: true)); // stale-while-revalidate
            return current.Engine;
        }
        var loaded = await partition.StartLoad(Loader(context, refresh: false)).WaitAsync(cancellationToken);
        return loaded.Engine;
    }

    /// <summary>
    /// The load for a partition. Services are resolved now, while the caller's scope is alive: the load runs in the
    /// background, in its own DI scope, and may outlive the request or circuit that triggered it.
    /// </summary>
    private Func<Task<Snapshot>> Loader(GridContext context, bool refresh)
    {
        var scopeFactory = context.Services.GetService<IServiceScopeFactory>();
        var logger = context.Services.GetService<ILoggerFactory>()?.CreateLogger("ServerGrid.MemoryCache") ?? NullLogger.Instance;
        return async () =>
        {
            var started = Stopwatch.GetTimestamp();
            try
            {
                await using var scope = scopeFactory?.CreateAsyncScope();
                var loadContext = scope is { } s ? context.WithServices(s.ServiceProvider) : context;
                var items = await _loader(loadContext, CancellationToken.None);
                var array = items as T[] ?? items.ToArray();
                _strings?.Apply(array);
                logger.LogInformation("Grid '{GridId}' loaded {RowCount} rows into memory for partition '{Partition}' in {ElapsedMs:F0} ms.",
                    context.GridId, array.Length, context.Partition, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                return new Snapshot(new InMemoryGridEngine<T>(Columns, array, _options), DateTimeOffset.UtcNow);
            }
            catch (Exception ex)
            {
                if (refresh)
                    logger.LogError(ex, "Grid '{GridId}' failed to refresh its memory cache for partition '{Partition}'. It keeps serving the data loaded earlier and retries in {RetrySeconds} s or later.",
                        context.GridId, context.Partition, RetryAfterFailure.TotalSeconds);
                else
                    logger.LogError(ex, "Grid '{GridId}' failed to load its memory cache for partition '{Partition}'.", context.GridId, context.Partition);
                throw;
            }
        };
    }

    private sealed record Snapshot(InMemoryGridEngine<T> Engine, DateTimeOffset LoadedAt);

    private sealed class Partition
    {
        private readonly Lock _lock = new();
        private Task<Snapshot>? _loading;
        public Snapshot? Current { get; private set; }

        /// <summary>No refresh is started before this time (set after a failed load).</summary>
        public DateTimeOffset RetryAt { get; private set; }

        public Task<Snapshot> StartLoad(Func<Task<Snapshot>> load)
        {
            lock (_lock)
            {
                if (_loading is not null) return _loading;
                var task = Task.Run(load);
                _loading = task;
                task.ContinueWith(t =>
                {
                    lock (_lock)
                    {
                        if (t.IsCompletedSuccessfully) Current = t.Result;
                        else
                        {
                            _ = t.Exception; // observed: already logged, and a background refresh has no awaiter
                            RetryAt = DateTimeOffset.UtcNow + RetryAfterFailure;
                        }
                        _loading = null;
                    }
                }, TaskScheduler.Default);
                return task;
            }
        }
    }
}

/// <summary>Query execution over one immutable array of items, with small LRU caches of views and group lists.</summary>
internal sealed class InMemoryGridEngine<T>
{
    private readonly T[] _items;
    private readonly InMemoryGridOptions _options;
    private readonly GridExpressionBuilder<T> _builder;
    private readonly LruCache<Task<T[]>> _views;
    private readonly LruCache<Task<List<GridGroupRow>>> _groups;

    public InMemoryGridEngine(GridColumnMap<T> columns, T[] items, InMemoryGridOptions options)
    {
        Columns = columns;
        _items = items;
        _options = options;
        _builder = new GridExpressionBuilder<T>(columns, OrdinalIgnoreCaseMatcher.Instance, ExpressionTarget.InMemory, (options as InMemoryGridOptions<T>)?.Search);
        _views = new LruCache<Task<T[]>>(options.MaxCachedViews);
        _groups = new LruCache<Task<List<GridGroupRow>>>(options.MaxCachedViews);
    }

    public GridColumnMap<T> Columns { get; }
    public int Count => _items.Length;

    public async Task<GridRowsResult> GetRowsAsync(GridQuery query, CancellationToken cancellationToken)
    {
        if (query.IsGroupLevel)
        {
            var groupColumn = Columns[query.GroupColumn!];
            var aggregates = query.Aggregates.Select(a => (Columns[a.Column], a.Func)).ToList();
            var groups = await _groups.GetOrAdd($"{query.ViewKey()}|{query.AggregatesKey()}", async () =>
            {
                var rows = await GetViewAsync(query.EffectiveFilter(), query.QuickSearch, [], CancellationToken.None);
                return await Task.Run(() => GridGrouping.Compute(rows, groupColumn, aggregates, CancellationToken.None));
            }).WaitAsync(cancellationToken);
            return GridGrouping.Page(groups, query);
        }

        var view = await GetViewAsync(query.EffectiveFilter(), query.QuickSearch, query.Sort, cancellationToken);
        if (query.StartRow >= view.Length || query.Count == 0) return GridRowsResult.FromRows([], view.Length);
        var take = Math.Min(query.Count, view.Length - query.StartRow);
        var block = new object[take];
        for (var i = 0; i < take; i++) block[i] = view[query.StartRow + i]!;
        return GridRowsResult.FromRows(block, view.Length);
    }

    public async Task<GridValuesResult> GetValuesAsync(GridValuesQuery query, CancellationToken cancellationToken)
    {
        var column = Columns[query.Column];
        var rows = await GetViewAsync(query.EffectiveFilter(), query.QuickSearch, [], cancellationToken);
        var getter = column.Getter;
        return await Task.Run(() =>
        {
            var set = new HashSet<object>();
            var hasBlanks = false;
            for (var i = 0; i < rows.Length; i++)
            {
                if ((i & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
                var value = getter(rows[i]);
                if (value is null or string { Length: 0 }) hasBlanks = true;
                else set.Add(value);
            }

            IEnumerable<object> values = set;
            if (query.Search is { } search)
            {
                values = values.Where(v => GridFormatting.Format(v, column.Schema.Format).Contains(search, StringComparison.OrdinalIgnoreCase));
                hasBlanks &= "(Blanks)".Contains(search, StringComparison.OrdinalIgnoreCase);
            }
            var ordered = column.IsText
                ? values.OrderBy(v => (string)v, _options.StringSortComparer).ToList()
                : values.OrderBy(v => v, ValueComparer.Instance).ToList();
            var truncated = ordered.Count > query.Limit;
            return new GridValuesResult(truncated ? ordered.GetRange(0, query.Limit) : ordered, hasBlanks, truncated);
        }, cancellationToken);
    }

    /// <summary>Filtered (and sorted) items, cached per filter/sort state.</summary>
    public Task<T[]> GetViewAsync(GridFilter? filter, string? quickSearch, IReadOnlyList<GridSort> sort, CancellationToken cancellationToken)
    {
        var key = $"{filter?.ToKey()}||q:{quickSearch}||s:{string.Join(',', sort.Select(s => s.Column + (s.Descending ? "↓" : "↑")))}";
        return _views.GetOrAdd(key, () => Task.Run(async () =>
        {
            // Sorted views reuse the cached filtered view (in load order) for the same filter.
            var filtered = await GetUnsortedViewAsync(filter, quickSearch);
            var ranked = sort.Count == 0 && quickSearch is not null && _builder.Ranks;
            if (sort.Count == 0 && !ranked) return filtered;
            return _builder.ApplySort(filtered.AsQueryable(), sort, rowKeyTieBreaker: false, _options.StringSortComparer, quickSearch).ToArray();
        })).WaitAsync(cancellationToken);
    }

    private Task<T[]> GetUnsortedViewAsync(GridFilter? filter, string? quickSearch) =>
        _views.GetOrAdd($"{filter?.ToKey()}||q:{quickSearch}||unsorted", () => Task.Run(() =>
        {
            var predicate = _builder.BuildPredicate(filter, quickSearch)?.Compile();
            return predicate is null ? _items : _items.Where(predicate).ToArray();
        }));

    /// <summary>Tiny thread-safe LRU; values are tasks so concurrent requests for the same view share one computation.</summary>
    private sealed class LruCache<TValue>(int capacity) where TValue : Task
    {
        private readonly Lock _lock = new();
        private readonly LinkedList<(string Key, TValue Value)> _order = new();
        private readonly Dictionary<string, LinkedListNode<(string Key, TValue Value)>> _map = new();

        public TValue GetOrAdd(string key, Func<TValue> factory)
        {
            lock (_lock)
            {
                if (_map.TryGetValue(key, out var node) && !node.Value.Value.IsFaulted && !node.Value.Value.IsCanceled)
                {
                    _order.Remove(node);
                    _order.AddFirst(node);
                    return node.Value.Value;
                }
                if (node is not null) { _order.Remove(node); _map.Remove(key); }
                var value = factory();
                _map[key] = _order.AddFirst((key, value));
                while (_map.Count > Math.Max(1, capacity))
                {
                    var last = _order.Last!;
                    _order.RemoveLast();
                    _map.Remove(last.Value.Key);
                }
                return value;
            }
        }
    }
}
