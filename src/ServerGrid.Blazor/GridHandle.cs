namespace ServerGrid.Blazor;

/// <summary>
/// Connects a grid to toolbar parts placed elsewhere on the page, as <c>PaginationState</c> does for QuickGrid: the
/// page creates one, gives it to the grid (<c>Handle</c>) and to the parts (<c>Grid</c>), and the parts work as soon
/// as the grid has loaded. Until then they show nothing (<see cref="CanQuickSearch"/> is false).
/// <code>
/// &lt;GridSearch Grid="_trades" /&gt;
/// &lt;ServerGrid TItem="Trade" Grid="trades" Handle="_trades" /&gt;
/// @code { private readonly GridHandle _trades = new(); }
/// </code>
/// </summary>
public sealed class GridHandle : IServerGrid
{
    private IServerGrid? _grid;

    internal void Attach(IServerGrid grid)
    {
        if (ReferenceEquals(grid, _grid)) return;
        if (_grid is not null) throw new InvalidOperationException("A GridHandle belongs to one grid; give each grid a handle of its own.");
        _grid = grid;
        grid.Changed += OnChanged;
    }

    internal void Detach(IServerGrid grid)
    {
        if (!ReferenceEquals(grid, _grid)) return;
        grid.Changed -= OnChanged;
        _grid = null;
        OnChanged();
    }

    private void OnChanged() => Changed?.Invoke();

    /// <inheritdoc />
    public bool CanQuickSearch => _grid?.CanQuickSearch ?? false;

    /// <inheritdoc />
    public string QuickSearchText => _grid?.QuickSearchText ?? string.Empty;

    /// <inheritdoc />
    public Task SetQuickSearchAsync(string? text) => _grid?.SetQuickSearchAsync(text) ?? Task.CompletedTask;

    /// <inheritdoc />
    public bool HasActiveFilters => _grid?.HasActiveFilters ?? false;

    /// <inheritdoc />
    public Task ClearFiltersAsync() => _grid?.ClearFiltersAsync() ?? Task.CompletedTask;

    /// <inheritdoc />
    public string StatusText => _grid?.StatusText ?? string.Empty;

    /// <inheritdoc />
    public bool IsLoading => _grid?.IsLoading ?? false;

    /// <inheritdoc />
    public event Action? Changed;
}
