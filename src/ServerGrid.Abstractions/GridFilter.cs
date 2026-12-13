using System.Text;
using System.Text.Json.Serialization;

namespace ServerGrid;

/// <summary>
/// A filter expression over grid columns. Front ends translate their own filter models (AG Grid's filterModel, the
/// Blazor grid's Excel-style menus) into this tree, so data sources never depend on a particular UI library.
/// </summary>
/// <remarks>
/// Wire format: <c>{"type":"and","filters":[...]}</c>, <c>{"type":"or","filters":[...]}</c>,
/// <c>{"type":"condition","column":"x","operator":"contains","value":"a","value2":null}</c>,
/// <c>{"type":"set","column":"x","values":["a",null],"exclude":false}</c> (a <c>null</c> in values means "(Blanks)").
/// </remarks>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(AndFilter), "and")]
[JsonDerivedType(typeof(OrFilter), "or")]
[JsonDerivedType(typeof(ConditionFilter), "condition")]
[JsonDerivedType(typeof(SetFilter), "set")]
public abstract record GridFilter
{
    /// <summary>AND of the non-null filters; <c>null</c> when there are none, the filter itself when there is one.</summary>
    public static GridFilter? All(params IEnumerable<GridFilter?> filters)
    {
        var list = Flatten<AndFilter>(filters, a => a.Filters);
        return list.Count switch { 0 => null, 1 => list[0], _ => new AndFilter(list) };
    }

    /// <summary>OR of the non-null filters; <c>null</c> when there are none.</summary>
    public static GridFilter? Any(params IEnumerable<GridFilter?> filters)
    {
        var list = Flatten<OrFilter>(filters, o => o.Filters);
        return list.Count switch { 0 => null, 1 => list[0], _ => new OrFilter(list) };
    }

    /// <summary>
    /// The filter as a list of terms that must all hold, for sources that take one criterion per field (a REST API's
    /// query parameters, a repository's criteria object): nested ANDs are flattened, and a null filter gives an empty
    /// list. Each term is a <see cref="ConditionFilter"/> or a <see cref="SetFilter"/>. A filter with an OR cannot be
    /// listed this way, so it is refused with a <see cref="GridQueryException"/> (the user sees its message).
    /// </summary>
    public static IReadOnlyList<GridFilter> AndTerms(GridFilter? filter) => filter switch
    {
        null => [],
        AndFilter and => [.. and.Filters.SelectMany(AndTerms)],
        OrFilter => throw new GridQueryException("This grid cannot combine filters with OR."),
        _ => [filter],
    };

    /// <summary>Every column key referenced anywhere in the tree.</summary>
    public abstract IEnumerable<string> ReferencedColumns();

    /// <summary>
    /// The filter with every condition on <paramref name="column"/> removed (used for Excel-style value lists, which
    /// ignore their own column's filter). An OR branch that mentions the column is dropped entirely, which widens the result.
    /// </summary>
    public abstract GridFilter? Without(string column);

    /// <summary>Rebuilds the tree, replacing leaves. Returning <c>null</c> from a callback removes that leaf.</summary>
    public abstract GridFilter? Rewrite(Func<ConditionFilter, GridFilter?> condition, Func<SetFilter, GridFilter?> set);

    /// <summary>Total number of nodes, for request-size limits.</summary>
    [JsonIgnore]
    public abstract int NodeCount { get; }

    internal abstract void WriteKey(StringBuilder sb);

    /// <summary>Stable textual key for caching (set values are order-independent).</summary>
    public string ToKey()
    {
        var sb = new StringBuilder();
        WriteKey(sb);
        return sb.ToString();
    }

    private static List<GridFilter> Flatten<T>(IEnumerable<GridFilter?> filters, Func<T, IReadOnlyList<GridFilter>> children) where T : GridFilter
    {
        var list = new List<GridFilter>();
        foreach (var f in filters)
        {
            if (f is null) continue;
            if (f is T same) list.AddRange(children(same));
            else list.Add(f);
        }
        return list;
    }
}

public sealed record AndFilter(IReadOnlyList<GridFilter> Filters) : GridFilter
{
    public override IEnumerable<string> ReferencedColumns() => Filters.SelectMany(f => f.ReferencedColumns());
    public override GridFilter? Without(string column) => All(Filters.Select(f => f.Without(column)));
    public override GridFilter? Rewrite(Func<ConditionFilter, GridFilter?> condition, Func<SetFilter, GridFilter?> set) =>
        All(Filters.Select(f => f.Rewrite(condition, set)));
    [JsonIgnore]
    public override int NodeCount => 1 + Filters.Sum(f => f.NodeCount);

    internal override void WriteKey(StringBuilder sb)
    {
        sb.Append("and(");
        foreach (var key in Filters.Select(f => f.ToKey()).Order(StringComparer.Ordinal)) sb.Append(key).Append(';');
        sb.Append(')');
    }
}

public sealed record OrFilter(IReadOnlyList<GridFilter> Filters) : GridFilter
{
    public override IEnumerable<string> ReferencedColumns() => Filters.SelectMany(f => f.ReferencedColumns());
    public override GridFilter? Without(string column) => ReferencedColumns().Contains(column) ? null : this;
    public override GridFilter? Rewrite(Func<ConditionFilter, GridFilter?> condition, Func<SetFilter, GridFilter?> set) =>
        Any(Filters.Select(f => f.Rewrite(condition, set)));
    [JsonIgnore]
    public override int NodeCount => 1 + Filters.Sum(f => f.NodeCount);

    internal override void WriteKey(StringBuilder sb)
    {
        sb.Append("or(");
        foreach (var key in Filters.Select(f => f.ToKey()).Order(StringComparer.Ordinal)) sb.Append(key).Append(';');
        sb.Append(')');
    }
}

/// <summary>A single comparison. <see cref="Value2"/> is only used by <see cref="FilterOperator.Between"/>.</summary>
public sealed record ConditionFilter(string Column, FilterOperator Operator, object? Value = null, object? Value2 = null) : GridFilter
{
    public override IEnumerable<string> ReferencedColumns() => [Column];
    public override GridFilter? Without(string column) => Column == column ? null : this;
    public override GridFilter? Rewrite(Func<ConditionFilter, GridFilter?> condition, Func<SetFilter, GridFilter?> set) => condition(this);
    [JsonIgnore]
    public override int NodeCount => 1;

    internal override void WriteKey(StringBuilder sb) =>
        sb.Append("c:").Append(Column).Append('|').Append(Operator).Append('|')
          .Append(GridKeys.FormatValue(Value)).Append('|').Append(GridKeys.FormatValue(Value2));
}

/// <summary>
/// Value-list filter. With <see cref="Exclude"/> = false only rows whose value is in <see cref="Values"/> pass; with
/// true those rows are removed (cheap "untick a few of 50,000"). A <c>null</c> entry means blank (null or empty string).
/// Matching is exact (no case folding), so it is also used for group keys.
/// </summary>
public sealed record SetFilter(string Column, IReadOnlyList<object?> Values, bool Exclude = false) : GridFilter
{
    public override IEnumerable<string> ReferencedColumns() => [Column];
    public override GridFilter? Without(string column) => Column == column ? null : this;
    public override GridFilter? Rewrite(Func<ConditionFilter, GridFilter?> condition, Func<SetFilter, GridFilter?> set) => set(this);
    [JsonIgnore]
    public override int NodeCount => 1;

    internal override void WriteKey(StringBuilder sb)
    {
        sb.Append("s:").Append(Column).Append('|').Append(Exclude ? '-' : '+').Append('|');
        foreach (var v in Values.Select(GridKeys.FormatValue).Order(StringComparer.Ordinal)) sb.Append(v).Append('\u001f');
    }
}
