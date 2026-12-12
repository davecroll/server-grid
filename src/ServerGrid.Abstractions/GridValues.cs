using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;

namespace ServerGrid;

/// <summary>Helpers for column keys and cache keys.</summary>
public static class GridKeys
{
    /// <summary>
    /// Default column key for a member-access expression: the camelCased member path with segments concatenated,
    /// e.g. <c>t =&gt; t.TradeDate</c> → <c>tradeDate</c>, <c>t =&gt; t.Instrument.Name</c> → <c>instrumentName</c>.
    /// Returns null for anything that is not a plain member chain.
    /// </summary>
    public static string? FromExpression(LambdaExpression selector)
    {
        var parts = new List<string>();
        var node = selector.Body;
        if (node is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert) node = convert.Operand;
        while (node is MemberExpression member)
        {
            parts.Add(member.Member.Name);
            node = member.Expression;
        }
        if (node is not ParameterExpression || parts.Count == 0) return null;
        parts.Reverse();
        var joined = string.Concat(parts);
        return JsonNamingPolicy.CamelCase.ConvertName(joined);
    }

    /// <summary>Invariant, type-tagged text for a value, used in cache keys.</summary>
    public static string FormatValue(object? value) => value switch
    {
        null => "∅",
        string s => "s:" + s,
        DateOnly d => "d:" + d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTime dt => "t:" + dt.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset dto => "o:" + dto.ToString("O", CultureInfo.InvariantCulture),
        JsonElement e => "j:" + e.GetRawText(),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };
}

/// <summary>Converts loosely-typed values (JSON elements, strings from UI inputs) to a column's CLR type.</summary>
public static class GridValueConverter
{
    /// <summary>The CLR type values of <paramref name="column"/> are converted to (non-nullable).</summary>
    public static Type TargetType(GridColumnSchema column)
    {
        if (column.ClrType is { } clr) return Nullable.GetUnderlyingType(clr) ?? clr;
        return column.DataType switch
        {
            GridDataType.Number => typeof(decimal),
            GridDataType.Date => typeof(DateOnly),
            GridDataType.DateTime => typeof(DateTime),
            GridDataType.Boolean => typeof(bool),
            _ => typeof(string),
        };
    }

    /// <summary>
    /// Converts <paramref name="raw"/> for use in a filter or group key of <paramref name="column"/>.
    /// For date-time columns a date-only input (<c>yyyy-MM-dd</c>) becomes a <see cref="DateOnly"/>, which the LINQ
    /// sources interpret as "that whole day".
    /// </summary>
    public static object? ConvertForColumn(object? raw, GridColumnSchema column)
    {
        if (raw is JsonElement element) raw = Unwrap(element);
        if (raw is null) return null;
        if (raw is string { Length: 0 } && column.DataType != GridDataType.Text) return null; // empty input = blank
        var target = TargetType(column);
        try
        {
            if (column.DataType == GridDataType.DateTime && raw is string s && s.Length == 10 &&
                DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                return day;
            if (column.DataType == GridDataType.DateTime && raw is DateOnly) return raw;
            return Convert(raw, target);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or ArgumentException)
        {
            throw new GridQueryException($"Value '{raw}' is not valid for column '{column.Header ?? column.Key}'.") { Column = column.Key, Value = raw };
        }
    }

    /// <summary>Converts a value to <paramref name="target"/> (nullable targets are unwrapped).</summary>
    public static object? Convert(object? value, Type target)
    {
        if (value is JsonElement element) value = Unwrap(element);
        if (value is null) return null;
        target = Nullable.GetUnderlyingType(target) ?? target;
        if (target.IsInstanceOfType(value)) return value;

        if (target == typeof(string)) return System.Convert.ToString(value, CultureInfo.InvariantCulture);
        var text = System.Convert.ToString(value, CultureInfo.InvariantCulture)!.Trim();
        if (target.IsEnum) return Enum.Parse(target, text, ignoreCase: true);
        if (target == typeof(DateOnly)) return value is DateTime dt ? DateOnly.FromDateTime(dt) : DateOnly.Parse(text[..Math.Min(10, text.Length)], CultureInfo.InvariantCulture);
        if (target == typeof(DateTime)) return value is DateOnly d ? d.ToDateTime(TimeOnly.MinValue) : DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        if (target == typeof(DateTimeOffset)) return DateTimeOffset.Parse(text, CultureInfo.InvariantCulture);
        if (target == typeof(TimeOnly)) return TimeOnly.Parse(text, CultureInfo.InvariantCulture);
        if (target == typeof(Guid)) return Guid.Parse(text);
        if (target == typeof(bool))
        {
            return text.ToLowerInvariant() switch
            {
                "true" or "1" or "yes" => true,
                "false" or "0" or "no" => false,
                _ => throw new FormatException(),
            };
        }
        if (target == typeof(decimal)) return decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
        if (target == typeof(double) || target == typeof(float))
            return System.Convert.ChangeType(double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture), target, CultureInfo.InvariantCulture);
        if (target.IsPrimitive && text.IndexOfAny(['e', 'E', '.']) >= 0)
            return System.Convert.ChangeType(decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture), target, CultureInfo.InvariantCulture);
        return System.Convert.ChangeType(text, target, CultureInfo.InvariantCulture);
    }

    private static object? Unwrap(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number => e.TryGetDecimal(out var d) ? d : e.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw new GridQueryException($"Unsupported JSON value: {e.GetRawText()}"),
    };
}
