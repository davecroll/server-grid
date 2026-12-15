using System.Security.Claims;

namespace ServerGrid;

/// <summary>
/// A registered grid: its schema, data source and policies. Both the HTTP endpoints and the Blazor component go
/// through <see cref="GetRowsAsync"/>/<see cref="GetValuesAsync"/>, which validate and normalise queries first.
/// </summary>
public sealed class GridDefinition
{
    public required GridSchema Schema { get; init; }
    public required IGridDataSource DataSource { get; init; }
    public IGridRowAccessor RowAccessor { get; init; } = DictionaryRowAccessor.Instance;

    /// <summary>CLR type of leaf rows returned by the source, when known (typed front ends check it up front).</summary>
    public Type? RowType { get; init; }

    /// <summary>
    /// Cache partition for a caller. By default every caller shares one partition: caches are a read model of the
    /// data, not per-user state. Return a tenant id when tenants' data truly lives apart (e.g. a database per tenant).
    /// </summary>
    public Func<ClaimsPrincipal, IServiceProvider, string>? PartitionBy { get; init; }

    /// <summary>
    /// Only signed-in users may use the grid; with <see cref="AuthorizationPolicy"/>, only those the policy allows.
    /// False means anonymous access. Setting a policy implies it.
    /// </summary>
    public bool RequiresAuthentication { get => field || AuthorizationPolicy is not null; init; }

    /// <summary>Authorization policy a signed-in user must also satisfy; null for any signed-in user.</summary>
    public string? AuthorizationPolicy { get; init; }

    /// <summary>The grid's request limits (<see cref="GridSchema.Limits"/>).</summary>
    public GridLimits Limits => Schema.Limits;

    /// <summary>
    /// The grid's caches, for <see cref="IGridRegistry.Invalidate"/>: the source's own (cached counts, in-memory rows)
    /// or the memory cache over it. Kept separately because <see cref="DataSource"/> may be wrapped by decorators.
    /// </summary>
    public IGridCacheControl? CacheControl { get; init; }

    /// <summary>
    /// Creates a memory cache over <see cref="DataSource"/>, used when the grid is registered with
    /// <c>WithMemoryCache()</c>. Set by grid builders that know how to hold their rows in memory; null when the grid
    /// cannot be cached (or already runs in memory).
    /// </summary>
    public Func<GridCacheOptions, IGridDataSource>? CreateMemoryCache { get; init; }

    /// <summary>Computes the grid's extras (<see cref="GridSchema.Extras"/>) for each page of rows, in this order.</summary>
    public IReadOnlyList<GridEnricher> Enrichers { get; init; } = [];

    public string Id => Schema.Id;

    /// <summary>A copy of this grid served from a memory cache over its source.</summary>
    public GridDefinition WithMemoryCache(GridCacheOptions options)
    {
        if (CreateMemoryCache is null)
            throw new InvalidOperationException($"Grid '{Id}' cannot be cached in memory: it already runs in memory (FromItems, FromLoader), or its source cannot load all rows at once (an adapter without CanLoadAll, or FromSource without canLoadAll).");
        var cache = CreateMemoryCache(options);
        return new GridDefinition
        {
            Schema = Schema,
            DataSource = cache,
            CacheControl = cache as IGridCacheControl,
            RowAccessor = RowAccessor,
            RowType = RowType,
            PartitionBy = PartitionBy,
            RequiresAuthentication = RequiresAuthentication,
            AuthorizationPolicy = AuthorizationPolicy,
            Enrichers = Enrichers,
        };
    }

    public GridContext CreateContext(IServiceProvider services, ClaimsPrincipal user)
    {
        var partition = PartitionBy?.Invoke(user, services) ?? "";
        return new GridContext(Id, services, user, partition);
    }

    /// <summary>A block of rows or groups. Leaf rows get the grid's extras, computed after the source has read them.</summary>
    public async ValueTask<GridRowsResult> GetRowsAsync(GridQuery query, GridContext context, CancellationToken cancellationToken = default)
    {
        var result = await DataSource.GetRowsAsync(GridQueryNormalizer.Normalize(query, Schema, Limits), context, cancellationToken);
        if (Enrichers.Count == 0 || result.Rows is not { Count: > 0 } rows) return result;

        // One after another: enrichers may share the caller's scoped services (a DbContext), which are not thread-safe.
        var extras = new Dictionary<string, IReadOnlyList<object?>>(Enrichers.Count);
        foreach (var enricher in Enrichers)
        {
            var values = await enricher.ComputeAsync(rows, context, cancellationToken);
            if (values.Count != rows.Count)
                throw new InvalidOperationException(
                    $"Grid '{Id}': Enrich(\"{enricher.Name}\") returned {values.Count} values for {rows.Count} rows. Return one value per row, in row order.");
            extras[enricher.Name] = values;
        }
        return result with { Extras = extras };
    }

    public ValueTask<GridValuesResult> GetValuesAsync(GridValuesQuery query, GridContext context, CancellationToken cancellationToken = default) =>
        DataSource.GetValuesAsync(GridQueryNormalizer.Normalize(query, Schema, Limits), context, cancellationToken);

    /// <summary>Validates a filter against this grid (columns, operators, values) and converts its values. Throws <see cref="GridQueryException"/>.</summary>
    public GridFilter? NormalizeFilter(GridFilter? filter) => GridQueryNormalizer.NormalizeFilter(filter, Schema, Limits);
}

/// <summary>Looks up registered grids by id.</summary>
public interface IGridRegistry
{
    IReadOnlyCollection<string> GridIds { get; }
    GridDefinition? Find(string id);

    /// <summary>
    /// Drops a grid's cached data (its memory cache, cached counts and group lists), for one partition or for all
    /// when <paramref name="partition"/> is null, so the next request reads fresh data. Call it after changing the
    /// data a grid shows. A grid without caches ignores it.
    /// </summary>
    /// <exception cref="ArgumentException">No grid has this id.</exception>
    void Invalidate(string gridId, string? partition = null);
}

/// <summary>
/// One grid, registered in DI on its own (<c>services.AddGrid&lt;TradesGrid&gt;()</c>), typically by the feature that
/// owns it. Implementations are singletons created by DI, so they can take constructor dependencies.
/// <see cref="Build"/> runs once, when the app starts, so a misconfigured grid stops the app instead of failing a request.
/// </summary>
public interface IGridConfiguration
{
    string Id { get; }
    GridDefinition Build(IServiceProvider services);
}

/// <summary>Grid configuration from a delegate (<c>services.AddGrid("id", sp =&gt; ...)</c>).</summary>
internal sealed class DelegateGridConfiguration(string id, Func<IServiceProvider, GridDefinition> build) : IGridConfiguration
{
    public string Id => id;
    public GridDefinition Build(IServiceProvider services) => build(services);
}

internal sealed class GridRegistry : IGridRegistry
{
    private readonly Dictionary<string, Lazy<GridDefinition>> _grids = new(StringComparer.OrdinalIgnoreCase);

    public GridRegistry(IEnumerable<IGridConfiguration> configurations, IEnumerable<GridCacheRegistration> caches, IServiceProvider services)
    {
        var cacheList = caches.ToList();
        foreach (var configuration in configurations)
        {
            var cache = cacheList.LastOrDefault(c => c.Matches(configuration));
            var lazy = new Lazy<GridDefinition>(() =>
            {
                try
                {
                    var definition = configuration.Build(services);
                    if (!string.Equals(definition.Id, configuration.Id, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"Grid configuration '{configuration.Id}' built a definition with id '{definition.Id}'.");
                    return cache is null ? definition : definition.WithMemoryCache(cache.Options);
                }
                catch (Exception e) when (!e.Message.Contains($"'{configuration.Id}'", StringComparison.OrdinalIgnoreCase))
                {
                    // Every build error names its grid, so a message from deep in the builder still says where to look.
                    var source = configuration is DelegateGridConfiguration ? "" : $" ({configuration.GetType().Name})";
                    throw new InvalidOperationException($"Grid '{configuration.Id}'{source}: {e.Message}", e);
                }
            }, LazyThreadSafetyMode.ExecutionAndPublication);
            if (!_grids.TryAdd(configuration.Id, lazy)) throw new InvalidOperationException($"Grid '{configuration.Id}' is registered twice.");
        }
    }

    public IReadOnlyCollection<string> GridIds => _grids.Keys;

    public GridDefinition? Find(string id) => _grids.TryGetValue(id, out var lazy) ? lazy.Value : null;

    public void Invalidate(string gridId, string? partition = null)
    {
        var definition = Find(gridId) ?? throw new ArgumentException($"No grid has the id '{gridId}'.", nameof(gridId));
        (definition.CacheControl ?? definition.DataSource as IGridCacheControl)?.Invalidate(partition);
    }
}

/// <summary>Thrown for invalid queries (unknown columns, bad values, limits exceeded). Hosts map it to HTTP 400.</summary>
public sealed class GridQueryException(string message) : Exception(message)
{
    /// <summary>Key of the column the problem concerns, when there is one.</summary>
    public string? Column { get; init; }

    /// <summary>The offending value, when the problem is a value that could not be converted.</summary>
    public object? Value { get; init; }
}
