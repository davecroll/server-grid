namespace ServerGrid.Blazor;

/// <summary>How the value-list part of a column filter is interpreted in the menu.</summary>
internal enum ValueSetMode
{
    /// <summary>No value-list restriction.</summary>
    None,
    /// <summary>Only rows whose value is in the set pass.</summary>
    Include,
    /// <summary>Rows whose value is in the set are removed. This is what makes "untick a few of 50,000 values" cheap.</summary>
    Exclude,
}

/// <summary>
/// The grid keeps one Excel-style filter per column, expressed in protocol terms as
/// <c>GridFilter.All(condition?, set?)</c>: an optional <see cref="ConditionFilter"/> (operands are the text the user
/// typed; the grid definition converts them) AND an optional <see cref="SetFilter"/> (a <c>null</c> value = "(Blanks)").
/// </summary>
internal static class ColumnFilters
{
    public static GridFilter? Create(string column, FilterOperator? op, string? value, string? value2, ValueSetMode mode, IEnumerable<object?> values)
    {
        ConditionFilter? condition = op is { } o
            ? new ConditionFilter(column, o,
                FilterOperators.NeedsOneOperand(o) ? value : null,
                FilterOperators.NeedsTwoOperands(o) ? value2 : null)
            : null;
        SetFilter? set = mode == ValueSetMode.None ? null : new SetFilter(column, values.ToList(), Exclude: mode == ValueSetMode.Exclude);
        return GridFilter.All(condition, set);
    }

    /// <summary>Splits a column filter built by <see cref="Create"/> back into its condition and value-list parts.</summary>
    public static (ConditionFilter? Condition, SetFilter? Set) Split(GridFilter? filter) => filter switch
    {
        ConditionFilter c => (c, null),
        SetFilter s => (null, s),
        AndFilter a => (a.Filters.OfType<ConditionFilter>().FirstOrDefault(), a.Filters.OfType<SetFilter>().FirstOrDefault()),
        _ => (null, null),
    };
}
