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

    /// <summary>
    /// The grid's extras for <see cref="Rows"/> (see <see cref="GridSchema.Extras"/>): by name, one value per row, in
    /// row order. Set by <see cref="GridDefinition.GetRowsAsync"/>, never by a data source.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore] // on the wire, each row carries its own extras
    public IReadOnlyDictionary<string, IReadOnlyList<object?>>? Extras { get; init; }

    /// <summary>The value of extra <paramref name="name"/> for the row at <paramref name="index"/> in <see cref="Rows"/>, or null.</summary>
    public object? Extra(int index, string name) =>
        Extras is not null && Extras.TryGetValue(name, out var values) && index >= 0 && index < values.Count ? values[index] : null;

    public static GridRowsResult FromRows(IReadOnlyList<object> rows, long? rowCount) => new() { Rows = rows, RowCount = rowCount };

    public static GridRowsResult FromGroups(IReadOnlyList<GridGroupRow> groups, long? rowCount) => new() { Groups = groups, RowCount = rowCount };
}

/// <summary>A group row: the key at this level, how many leaf rows it contains, and requested aggregates keyed by column.</summary>
public sealed record GridGroupRow(object? Key, long ChildCount, IReadOnlyDictionary<string, object?> Aggregates);

/// <summary>Distinct values of a column, sorted. Blanks are reported separately via <see cref="HasBlanks"/>.</summary>
public sealed record GridValuesResult(IReadOnlyList<object> Values, bool HasBlanks, bool Truncated);
