using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ServerGrid;

public static class GridServiceCollectionExtensions
{
    /// <summary>
    /// Registers one grid defined by a configuration class. Call once per grid; grids are independent.
    /// Chain <see cref="GridRegistration.WithMemoryCache"/> to serve it from memory.
    /// </summary>
    public static GridRegistration AddGrid<TGrid>(this IServiceCollection services) where TGrid : class, IGridConfiguration
    {
        AddRegistry(services);
        services.AddSingleton<IGridConfiguration, TGrid>();
        return new GridRegistration(services, gridId: null, typeof(TGrid));
    }

    /// <summary>
    /// Registers one grid from a delegate. The delegate runs once, with the root service provider: when the host starts
    /// (every grid is built then, so mistakes stop the app), or on first use where there is no host.
    /// </summary>
    public static GridRegistration AddGrid(this IServiceCollection services, string id, Func<IServiceProvider, GridDefinition> build)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        AddRegistry(services);
        services.AddSingleton<IGridConfiguration>(new DelegateGridConfiguration(id, build));
        return new GridRegistration(services, id, configurationType: null);
    }

    private static void AddRegistry(IServiceCollection services)
    {
        services.TryAddSingleton<IGridRegistry, GridRegistry>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, GridStartupValidation>());
    }
}

/// <summary>A grid being registered: deployment-level choices that sit outside the grid's own definition.</summary>
public sealed class GridRegistration
{
    private readonly string? _gridId;
    private readonly Type? _configurationType;

    internal GridRegistration(IServiceCollection services, string? gridId, Type? configurationType)
    {
        Services = services;
        _gridId = gridId;
        _configurationType = configurationType;
    }

    public IServiceCollection Services { get; }

    /// <summary>
    /// Serves the grid from an in-memory copy of its data, shared by all callers: loaded once, refreshed in the
    /// background, and filtered, sorted and grouped in memory. Quick search still runs in the grid's source (the
    /// database), so search behaves the same with or without the cache. Without this call every request goes to
    /// the source. Grids that already run in memory (<c>FromLoader</c>, <c>FromItems</c>) cannot be cached again.
    /// </summary>
    public GridRegistration WithMemoryCache(Action<GridCacheOptions>? configure = null)
    {
        var options = new GridCacheOptions();
        configure?.Invoke(options);
        Services.AddSingleton(new GridCacheRegistration(_gridId, _configurationType, options));
        return this;
    }
}

/// <summary>Settings for data held in memory: a memory cache (<see cref="GridRegistration.WithMemoryCache"/>) or an in-memory grid.</summary>
public class GridCacheOptions
{
    /// <summary>
    /// When set, data older than this is reloaded in the background on the next request while the current copy keeps
    /// serving (stale-while-revalidate). Null keeps data until the grid's cache is invalidated.
    /// </summary>
    public TimeSpan? RefreshInterval { get; set; }

    /// <summary>Filtered/sorted views (and group lists) kept per partition. Each view is one array of references.</summary>
    public int MaxCachedViews { get; set; } = 16;
}

/// <summary>Records that a grid is to be cached in memory. <see cref="GridRegistry"/> applies it when it builds the grid.</summary>
public sealed class GridCacheRegistration
{
    internal GridCacheRegistration(string? gridId, Type? configurationType, GridCacheOptions options)
    {
        GridId = gridId;
        ConfigurationType = configurationType;
        Options = options;
    }

    public string? GridId { get; }
    public Type? ConfigurationType { get; }
    public GridCacheOptions Options { get; }

    internal bool Matches(IGridConfiguration configuration) =>
        (GridId is not null && string.Equals(GridId, configuration.Id, StringComparison.OrdinalIgnoreCase)) ||
        (ConfigurationType is not null && ConfigurationType == configuration.GetType());
}

/// <summary>
/// Builds every registered grid when the host starts, so configuration mistakes (a missing source, a duplicate column,
/// a link to an unknown column, caching a grid that cannot be cached) stop the app with a clear message instead of
/// failing its first request. Building a grid does not query its data.
/// </summary>
internal sealed class GridStartupValidation(IGridRegistry registry) : Microsoft.Extensions.Hosting.IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var errors = new List<Exception>();
        foreach (var id in registry.GridIds)
        {
            try { registry.Find(id); }
            catch (Exception ex) { errors.Add(ex); }
        }
        return errors.Count switch
        {
            0 => Task.CompletedTask,
            1 => throw new InvalidOperationException($"A grid is misconfigured: {errors[0].Message}", errors[0]),
            _ => throw new AggregateException($"{errors.Count} grids are misconfigured: " + string.Join(" | ", errors.Select(e => e.Message)), errors),
        };
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
