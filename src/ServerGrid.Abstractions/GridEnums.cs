namespace ServerGrid;

/// <summary>Logical type of a column, independent of the CLR type. Drives filter UI, value coercion and formatting.</summary>
public enum GridDataType
{
    Text,
    Number,
    /// <summary>A calendar date with no time (DateOnly). Wire format <c>yyyy-MM-dd</c>.</summary>
    Date,
    /// <summary>A timestamp. Wire format ISO 8601 (<c>yyyy-MM-ddTHH:mm:ss</c>).</summary>
    DateTime,
    Boolean,
    /// <summary>A closed set of named values (C# enums serialise by name).</summary>
    Enum,
    Other,
}

public enum GridAggFunc { Sum, Avg, Min, Max, Count }

public enum SortDirection { Asc, Desc }

public enum GridPinned { Left, Right }

/// <summary>Condition operators. Which apply depends on the column's <see cref="GridDataType"/>; see <see cref="FilterOperators.For"/>.</summary>
public enum FilterOperator
{
    Contains,
    NotContains,
    EqualTo,
    NotEqualTo,
    StartsWith,
    EndsWith,
    GreaterThan,
    GreaterThanOrEqual,
    LessThan,
    LessThanOrEqual,
    /// <summary>Inclusive on both ends.</summary>
    Between,
    IsEmpty,
    IsNotEmpty,
}

public static class FilterOperators
{
    private static readonly FilterOperator[] Text =
    [
        FilterOperator.Contains, FilterOperator.NotContains, FilterOperator.EqualTo, FilterOperator.NotEqualTo,
        FilterOperator.StartsWith, FilterOperator.EndsWith, FilterOperator.IsEmpty, FilterOperator.IsNotEmpty,
    ];
    private static readonly FilterOperator[] Ordered =
    [
        FilterOperator.EqualTo, FilterOperator.NotEqualTo, FilterOperator.GreaterThan, FilterOperator.GreaterThanOrEqual,
        FilterOperator.LessThan, FilterOperator.LessThanOrEqual, FilterOperator.Between,
    ];
    private static readonly FilterOperator[] Discrete = [FilterOperator.EqualTo, FilterOperator.NotEqualTo];
    private static readonly FilterOperator[] Blank = [FilterOperator.IsEmpty, FilterOperator.IsNotEmpty];

    /// <summary>Operators that make sense for a column of the given type.</summary>
    public static IReadOnlyList<FilterOperator> For(GridDataType type, bool nullable) => type switch
    {
        GridDataType.Text => Text,
        GridDataType.Number or GridDataType.Date or GridDataType.DateTime => nullable ? [.. Ordered, .. Blank] : Ordered,
        GridDataType.Enum or GridDataType.Boolean => nullable ? [.. Discrete, .. Blank] : Discrete,
        _ => nullable ? Blank : [],
    };

    public static bool IsValidFor(FilterOperator op, GridColumnSchema column) =>
        op is FilterOperator.IsEmpty or FilterOperator.IsNotEmpty || For(column.DataType, column.Nullable).Contains(op);

    public static bool NeedsOneOperand(FilterOperator op) => op is not (FilterOperator.IsEmpty or FilterOperator.IsNotEmpty);

    public static bool NeedsTwoOperands(FilterOperator op) => op == FilterOperator.Between;

    public static string Describe(FilterOperator op) => op switch
    {
        FilterOperator.Contains => "contains",
        FilterOperator.NotContains => "does not contain",
        FilterOperator.EqualTo => "equals",
        FilterOperator.NotEqualTo => "does not equal",
        FilterOperator.StartsWith => "begins with",
        FilterOperator.EndsWith => "ends with",
        FilterOperator.GreaterThan => "is greater than",
        FilterOperator.GreaterThanOrEqual => "is greater than or equal to",
        FilterOperator.LessThan => "is less than",
        FilterOperator.LessThanOrEqual => "is less than or equal to",
        FilterOperator.Between => "is between",
        FilterOperator.IsEmpty => "is blank",
        FilterOperator.IsNotEmpty => "is not blank",
        _ => op.ToString(),
    };
}
