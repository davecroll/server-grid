using System.Security.Claims;

namespace ServerGrid;

/// <summary>
/// Supplies rows, group rows and value lists for a grid, answering the whole <see cref="GridQuery"/>. The sources in
/// ServerGrid.Core, ServerGrid.EntityFrameworkCore and ServerGrid.Sql implement it; for a hand-written source,
/// <c>GridAdapter&lt;T&gt;</c> (ServerGrid.Core) is simpler: it splits the query into rows, groups and values.
/// </summary>
/// <remarks>
/// Queries reaching a data source through <see cref="GridDefinition"/> are already validated against the schema:
/// column keys exist and allow the requested operation, and filter values / group keys are converted to the
/// column's CLR type (or a canonical type per <see cref="GridDataType"/>).
/// Implementations are shared across requests and must be thread-safe.
/// </remarks>
public interface IGridDataSource
{
    GridCapabilities Capabilities { get; }

    ValueTask<GridRowsResult> GetRowsAsync(GridQuery query, GridContext context, CancellationToken cancellationToken);

    ValueTask<GridValuesResult> GetValuesAsync(GridValuesQuery query, GridContext context, CancellationToken cancellationToken);
}

/// <summary>Implemented by sources that cache data (in-memory, memory cache) so it can be refreshed on demand.</summary>
public interface IGridCacheControl
{
    /// <summary>Drops cached data for one partition, or for all partitions when <paramref name="partition"/> is null.</summary>
    void Invalidate(string? partition = null);
}

/// <summary>Reads a column value from a row object returned by a data source.</summary>
public interface IGridRowAccessor
{
    object? GetValue(object row, string columnKey);
}

/// <summary>Row accessor for rows that are dictionaries keyed by column key (typical for hand-written sources).</summary>
internal sealed class DictionaryRowAccessor : IGridRowAccessor
{
    public static DictionaryRowAccessor Instance { get; } = new();

    public object? GetValue(object row, string columnKey) => row switch
    {
        IReadOnlyDictionary<string, object?> d => d.GetValueOrDefault(columnKey),
        IDictionary<string, object?> d => d.TryGetValue(columnKey, out var v) ? v : null,
        _ => throw new InvalidOperationException($"Row of type {row.GetType().Name} is not a dictionary; give the grid a row accessor."),
    };
}

/// <summary>
/// Per-call context handed to data sources: which grid, who is asking and with which services. A grid is a read
/// projection shared by every caller; <see cref="Partition"/> (e.g. the tenant, set with <c>PartitionBy</c>) keys its
/// caches. Access to a grid is decided by its authorization policy, not by the data source.
/// </summary>
public sealed class GridContext
{
    public GridContext(string gridId, IServiceProvider services, ClaimsPrincipal user, string partition)
    {
        GridId = gridId;
        Services = services;
        User = user;
        Partition = partition;
    }

    public string GridId { get; }
    public IServiceProvider Services { get; }
    public ClaimsPrincipal User { get; }
    public string Partition { get; }
    public IDictionary<string, object?> Items { get; } = new Dictionary<string, object?>();

    /// <summary>A copy bound to different services (e.g. a fresh DI scope for background work).</summary>
    public GridContext WithServices(IServiceProvider services)
    {
        var copy = new GridContext(GridId, services, User, Partition);
        foreach (var (k, v) in Items) copy.Items[k] = v;
        return copy;
    }
}
