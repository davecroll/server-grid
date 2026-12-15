namespace ServerGrid;

/// <summary>
/// Computes one of a grid's extras (<see cref="GridSchema.Extras"/>): a value for each row of a page, after the source
/// has read the page. It is given the whole page at once, so it can ask another service about every row in one call.
/// It runs on every request and its values are never cached, so they may depend on the caller
/// (<see cref="GridContext.User"/>) without touching the rows, counts and caches every caller shares.
/// </summary>
public sealed class GridEnricher
{
    private readonly Func<IReadOnlyList<object>, GridContext, CancellationToken, ValueTask<IReadOnlyList<object?>>> _compute;

    /// <param name="name">The extra's name in each row; not a column key.</param>
    /// <param name="compute">One value per row, in the order of the rows it is given.</param>
    public GridEnricher(string name, Func<IReadOnlyList<object>, GridContext, CancellationToken, ValueTask<IReadOnlyList<object?>>> compute)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name;
        _compute = compute;
    }

    public string Name { get; }

    public ValueTask<IReadOnlyList<object?>> ComputeAsync(IReadOnlyList<object> rows, GridContext context, CancellationToken cancellationToken) =>
        _compute(rows, context, cancellationToken);
}
