using System.Text.Json.Serialization;
using System.Text;

namespace ServerGrid;

public sealed record GridSort(string Column, SortDirection Direction = SortDirection.Asc)
{
    [JsonIgnore]
    public bool Descending => Direction == SortDirection.Desc;
}

/// <summary>An aggregate requested for group rows. Results are keyed by <see cref="Column"/>.</summary>
public sealed record GridAggregate(string Column, GridAggFunc Func);

/// <summary>
/// A request for one block of rows. When <see cref="GroupBy"/> is non-empty the request addresses one level of the
/// group hierarchy: <see cref="GroupKeys"/> is the path of keys from the top, so with GroupBy = [region, desk] and
/// GroupKeys = ["EMEA"] the source returns the desk groups inside EMEA, and with two keys it returns leaf rows.
/// </summary>
public sealed record GridQuery
{
    /// <summary>First row of the block (0-based, inclusive).</summary>
    public int StartRow { get; init; }

    /// <summary>End of the block (exclusive).</summary>
    public int EndRow { get; init; } = 100;

    public GridFilter? Filter { get; init; }

    /// <summary>
    /// Free text the grid searches for: by default "contains" on every quick-searchable column, or the grid's own
    /// search when it defines one. With no <see cref="Sort"/>, grids that rank matches return the best matches first.
    /// </summary>
    public string? QuickSearch { get; init; }

    public IReadOnlyList<GridSort> Sort { get; init; } = [];

    public IReadOnlyList<string> GroupBy { get; init; } = [];

    public IReadOnlyList<object?> GroupKeys { get; init; } = [];

    public IReadOnlyList<GridAggregate> Aggregates { get; init; } = [];

    /// <summary>
    /// Optional projection hint: only these columns are needed. Sources may ignore it and return full rows.
    /// </summary>
    public IReadOnlyList<string>? Select { get; init; }

    /// <summary>False when the caller does not need <see cref="GridRowsResult.RowCount"/> (saves a COUNT query).</summary>
    public bool IncludeRowCount { get; init; } = true;

    [JsonIgnore]
    public int Count => Math.Max(0, EndRow - StartRow);

    /// <summary>True when this request asks for group rows rather than leaf rows.</summary>
    [JsonIgnore]
    public bool IsGroupLevel => GroupKeys.Count < GroupBy.Count;

    /// <summary>The column being grouped at this level, or null for leaf rows.</summary>
    [JsonIgnore]
    public string? GroupColumn => IsGroupLevel ? GroupBy[GroupKeys.Count] : null;

    /// <summary>
    /// <see cref="Filter"/> combined with equality on each group key of the current path (exact match; a null key
    /// matches blanks). This is the full row predicate for the level.
    /// </summary>
    public GridFilter? EffectiveFilter()
    {
        if (GroupKeys.Count == 0) return Filter;
        var path = GroupKeys.Select((key, i) => (GridFilter?)new SetFilter(GroupBy[i], [key]));
        return GridFilter.All([Filter, .. path]);
    }

    /// <summary>Every column referenced by filtering, sorting, grouping and aggregation (not quick search).</summary>
    public IEnumerable<string> ReferencedColumns()
    {
        var path = GroupBy.Take(Math.Min(GroupBy.Count, GroupKeys.Count + 1));
        return (Filter?.ReferencedColumns() ?? [])
            .Concat(Sort.Select(s => s.Column))
            .Concat(path)
            .Concat(IsGroupLevel ? Aggregates.Select(a => a.Column) : [])
            .Distinct();
    }

    /// <summary>Key identifying the row set (filter, quick search, group path), independent of sort and paging.</summary>
    public string ViewKey()
    {
        var sb = new StringBuilder();
        sb.Append(EffectiveFilter()?.ToKey()).Append("||q:").Append(QuickSearch);
        if (IsGroupLevel) sb.Append("||g:").Append(GroupColumn);
        return sb.ToString();
    }

    public string SortKey() => string.Join(',', Sort.Select(s => s.Column + (s.Descending ? "↓" : "↑")));

    public string AggregatesKey() => string.Join(',', Aggregates.Select(a => a.Column + ":" + a.Func));
}

/// <summary>Request for the distinct values of one column (Excel-style value lists, AG Grid set filters).</summary>
public sealed record GridValuesQuery
{
    public required string Column { get; init; }

    /// <summary>
    /// Current filter. Conditions on <see cref="Column"/> itself are ignored (value lists show what the other
    /// filters leave), unless <see cref="IncludeOwnFilter"/> is set.
    /// </summary>
    public GridFilter? Filter { get; init; }

    public bool IncludeOwnFilter { get; init; }

    public string? QuickSearch { get; init; }

    /// <summary>Optional text the values must contain (case-insensitive, on the formatted value).</summary>
    public string? Search { get; init; }

    public int Limit { get; init; } = 1000;

    public GridFilter? EffectiveFilter() => IncludeOwnFilter ? Filter : Filter?.Without(Column);

    public string ViewKey() => $"{EffectiveFilter()?.ToKey()}||q:{QuickSearch}||v:{Column}||s:{Search}";
}
