namespace ServerGrid.Blazor;

/// <summary>
/// A <see cref="ServerGrid{TItem}"/> as its toolbar parts see it (<see cref="GridSearch"/>, <see cref="GridStatus"/>,
/// <see cref="GridClearFilters"/>), whatever its row type. Inside the grid's toolbar the parts find it themselves;
/// elsewhere on the page give them the grid's <see cref="GridHandle"/>.
/// </summary>
public interface IServerGrid
{
    /// <summary>False until the grid has loaded, and when its grid has no quick search: show no search box.</summary>
    bool CanQuickSearch { get; }

    /// <summary>The search text as typed; the grid searches for it once typing pauses.</summary>
    string QuickSearchText { get; }

    /// <summary>Sets the search text, as typing in the box does: the grid searches for it once typing pauses.</summary>
    Task SetQuickSearchAsync(string? text);

    /// <summary>True when a column filter or a search is active.</summary>
    bool HasActiveFilters { get; }

    /// <summary>Clears the column filters and the search text (not the page's <c>ExternalFilter</c>).</summary>
    Task ClearFiltersAsync();

    /// <summary>"Loading…", "1,234 rows", "12 of 1,234 rows (filtered)", or the load error.</summary>
    string StatusText { get; }

    /// <summary>True while rows are loading.</summary>
    bool IsLoading { get; }

    /// <summary>Raised after the grid renders, so parts placed outside it can show its current state.</summary>
    event Action? Changed;
}
