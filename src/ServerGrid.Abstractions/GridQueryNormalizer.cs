namespace ServerGrid;

/// <summary>
/// Validates queries against a schema and converts every value to the column's type. This is the security boundary:
/// after normalisation a data source only ever sees known columns, permitted operations and typed values.
/// </summary>
internal static class GridQueryNormalizer
{
    public static GridQuery Normalize(GridQuery query, GridSchema schema, GridLimits limits)
    {
        var start = Math.Max(0, query.StartRow);
        var end = Math.Max(start, query.EndRow);
        if (end - start > limits.MaxBlockSize)
            throw new GridQueryException($"A block may hold at most {limits.MaxBlockSize} rows; this request asked for {end - start}. The schema publishes the limit as limits.maxBlockSize.");

        var sorts = new List<GridSort>();
        foreach (var sort in query.Sort)
        {
            var column = schema.GetColumn(sort.Column);
            if (!column.Sortable) throw new GridQueryException($"Column '{column.Key}' is not sortable.");
            if (sorts.All(s => s.Column != sort.Column)) sorts.Add(sort);
        }

        if (query.GroupBy.Count > 0 && !schema.Capabilities.Grouping) throw new GridQueryException("This grid does not support grouping.");
        if (query.GroupBy.Count > limits.MaxGroupDepth) throw new GridQueryException($"At most {limits.MaxGroupDepth} group levels are allowed.");
        if (query.GroupKeys.Count > query.GroupBy.Count) throw new GridQueryException("More group keys than group columns.");
        var groupColumns = query.GroupBy.Select(key =>
        {
            var column = schema.GetColumn(key);
            if (!column.Groupable) throw new GridQueryException($"Column '{key}' cannot be grouped.");
            return column;
        }).ToList();
        if (groupColumns.Select(c => c.Key).Distinct().Count() != groupColumns.Count) throw new GridQueryException("A column appears twice in groupBy.");
        var groupKeys = query.GroupKeys.Select((k, i) => ConvertGroupKey(k, groupColumns[i])).ToList();

        var aggregates = new List<GridAggregate>();
        foreach (var agg in query.Aggregates)
        {
            if (!schema.Capabilities.Aggregation) throw new GridQueryException("This grid does not support aggregation.");
            var column = schema.GetColumn(agg.Column);
            if (!column.AggFuncs.Contains(agg.Func)) throw new GridQueryException($"Aggregate '{agg.Func}' is not allowed on column '{column.Key}'.");
            if (aggregates.All(a => a.Column != agg.Column)) aggregates.Add(agg);
        }

        var select = query.Select?.Select(k => schema.GetColumn(k).Key).Distinct().ToList();

        return query with
        {
            StartRow = start,
            EndRow = end,
            Sort = sorts,
            GroupBy = groupColumns.Select(c => c.Key).ToList(),
            GroupKeys = groupKeys,
            Aggregates = aggregates,
            Filter = NormalizeFilter(query.Filter, schema, limits),
            QuickSearch = NormalizeQuickSearch(query.QuickSearch, schema, limits),
            Select = select,
        };
    }

    public static GridValuesQuery Normalize(GridValuesQuery query, GridSchema schema, GridLimits limits)
    {
        if (!schema.Capabilities.ValueLists) throw new GridQueryException("This grid does not support value lists.");
        var column = schema.GetColumn(query.Column);
        if (!column.Filterable) throw new GridQueryException($"Column '{column.Key}' is not filterable.");
        var search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim();
        if (search?.Length > limits.MaxQuickSearchLength) throw new GridQueryException("Search text is too long.");
        return query with
        {
            Column = column.Key,
            Filter = NormalizeFilter(query.Filter, schema, limits),
            QuickSearch = NormalizeQuickSearch(query.QuickSearch, schema, limits),
            Search = search,
            Limit = Math.Clamp(query.Limit, 1, limits.MaxValues),
        };
    }

    public static GridFilter? NormalizeFilter(GridFilter? filter, GridSchema schema, GridLimits limits)
    {
        if (filter is null) return null;
        if (filter.NodeCount > limits.MaxFilterNodes) throw new GridQueryException($"Filter has more than {limits.MaxFilterNodes} nodes.");

        return filter.Rewrite(
            condition =>
            {
                var column = FilterableColumn(schema, condition.Column);
                if (!FilterOperators.IsValidFor(condition.Operator, column))
                    throw new GridQueryException($"Operator '{condition.Operator}' is not valid for column '{column.Key}'.");
                if (!FilterOperators.NeedsOneOperand(condition.Operator))
                    return condition with { Column = column.Key, Value = null, Value2 = null };

                var value = Convert(condition.Value, column);
                var value2 = FilterOperators.NeedsTwoOperands(condition.Operator) ? Convert(condition.Value2, column) : null;
                if (value is null && value2 is null) return null; // incomplete condition: ignore, like an empty filter box
                return condition with { Column = column.Key, Value = value, Value2 = value2 };
            },
            set =>
            {
                var column = FilterableColumn(schema, set.Column);
                if (set.Values.Count > limits.MaxSetValues) throw new GridQueryException($"Set filter has more than {limits.MaxSetValues} values.");
                var values = set.Values.Select(v => v is string { Length: 0 } ? null : ConvertGroupKey(v, column)).Distinct().ToList();
                return set with { Column = column.Key, Values = values };
            });
    }

    private static GridColumnSchema FilterableColumn(GridSchema schema, string key)
    {
        var column = schema.GetColumn(key);
        if (!column.Filterable) throw new GridQueryException($"Column '{key}' is not filterable.");
        return column;
    }

    private static object? Convert(object? raw, GridColumnSchema column)
    {
        var value = GridValueConverter.ConvertForColumn(raw, column);
        return value is string { Length: 0 } && column.DataType != GridDataType.Text ? null : value;
    }

    /// <summary>Group keys and set values are exact values of the column type (never date-only for date-time columns).</summary>
    private static object? ConvertGroupKey(object? raw, GridColumnSchema column)
    {
        var value = GridValueConverter.ConvertForColumn(raw, column);
        if (value is DateOnly d && GridValueConverter.TargetType(column) == typeof(DateTime)) return d.ToDateTime(TimeOnly.MinValue);
        if (value is string { Length: 0 }) return null;
        return value;
    }

    private static string? NormalizeQuickSearch(string? text, GridSchema schema, GridLimits limits)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!schema.Capabilities.QuickSearch) throw new GridQueryException("This grid does not support quick search.");
        text = text.Trim();
        if (text.Length > limits.MaxQuickSearchLength) throw new GridQueryException("Quick search text is too long.");
        return text;
    }
}
