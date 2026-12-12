namespace ServerGrid;

/// <summary>
/// One block of rows. Exactly one of <see cref="Rows"/> (leaf level) or <see cref="Groups"/> (group level) is set.
/// <see cref="RowCount"/> is the total number of rows/groups at this level, or null when unknown.
/// </summary>
public sealed record GridRowsResult
{
    public IReadOnlyList<object>? Rows { get; init; }
    public IReadOnlyList<GridGroupRow>? Groups { get; init; }
    public long? RowCount { get; init; }

    public static GridRowsResult FromRows(IReadOnlyList<object> rows, long? rowCount) => new() { Rows = rows, RowCount = rowCount };

    public static GridRowsResult FromGroups(IReadOnlyList<GridGroupRow> groups, long? rowCount) => new() { Groups = groups, RowCount = rowCount };
}

/// <summary>A group row: the key at this level, how many leaf rows it contains, and requested aggregates keyed by column.</summary>
public sealed record GridGroupRow(object? Key, long ChildCount, IReadOnlyDictionary<string, object?> Aggregates);

/// <summary>Distinct values of a column, sorted. Blanks are reported separately via <see cref="HasBlanks"/>.</summary>
public sealed record GridValuesResult(IReadOnlyList<object> Values, bool HasBlanks, bool Truncated);
