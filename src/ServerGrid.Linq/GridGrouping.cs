using System.Linq.Expressions;
using System.Reflection;

namespace ServerGrid.Linq;

/// <summary>
/// Group-level support shared by the LINQ sources: building a provider-translatable GroupBy/aggregate projection,
/// computing groups in memory, and ordering/paging the resulting group rows.
/// </summary>
internal static class GridGrouping
{
    private static readonly MethodInfo[] EnumerableMethods = typeof(Enumerable).GetMethods(BindingFlags.Public | BindingFlags.Static);

    /// <summary>
    /// <c>source.GroupBy(groupSelector).Select(g =&gt; new object[] { g.Key, g.LongCount(), agg1, agg2, ... })</c>.
    /// Each aggregate is a server-side SQL aggregate; the object[] is assembled client-side by the provider.
    /// </summary>
    public static IQueryable<object[]> BuildGroupQuery<T>(IQueryable<T> source, LinqGridColumn<T> groupColumn, IReadOnlyList<(LinqGridColumn<T> Column, GridAggFunc Func)> aggregates)
    {
        var keyType = groupColumn.ValueType;
        var groupBy = Expression.Call(typeof(Queryable), nameof(Queryable.GroupBy), [typeof(T), keyType], source.Expression, Expression.Quote(groupColumn.Selector));
        var groupingType = typeof(IGrouping<,>).MakeGenericType(keyType, typeof(T));
        var g = Expression.Parameter(groupingType, "g");

        var items = new List<Expression>
        {
            Box(Expression.Property(g, "Key")),
            Box(Expression.Call(Method(nameof(Enumerable.LongCount), 1).MakeGenericMethod(typeof(T)), g)),
        };
        items.AddRange(aggregates.Select(a => Box(Aggregate(g, a.Column, a.Func))));

        var projection = Expression.Lambda(Expression.NewArrayInit(typeof(object), items), g);
        var select = Expression.Call(typeof(Queryable), nameof(Queryable.Select), [groupingType, typeof(object[])], groupBy, Expression.Quote(projection));
        return source.Provider.CreateQuery<object[]>(select);
    }

    /// <summary>Turns provider results (key, count, aggregates...) into group rows, merging the null and "" groups.</summary>
    public static List<GridGroupRow> FromProjection<T>(IEnumerable<object[]> rows, LinqGridColumn<T> groupColumn, IReadOnlyList<(LinqGridColumn<T> Column, GridAggFunc Func)> aggregates)
    {
        var result = new List<GridGroupRow>();
        GridGroupRow? blank = null;
        foreach (var row in rows)
        {
            var key = row[0] is string { Length: 0 } ? null : row[0];
            var aggs = new Dictionary<string, object?>(aggregates.Count);
            for (var i = 0; i < aggregates.Count; i++) aggs[aggregates[i].Column.Key] = row[i + 2];
            var group = new GridGroupRow(key, Convert.ToInt64(row[1]), aggs);
            if (key is null && groupColumn.IsText)
            {
                blank = blank is null ? group : MergeBlank(blank, group, aggregates);
                continue;
            }
            result.Add(group);
        }
        if (blank is not null) result.Add(blank);
        return result;
    }

    /// <summary>Computes group rows over in-memory items in one pass.</summary>
    public static List<GridGroupRow> Compute<T>(IReadOnlyList<T> items, LinqGridColumn<T> groupColumn, IReadOnlyList<(LinqGridColumn<T> Column, GridAggFunc Func)> aggregates, CancellationToken cancellationToken)
    {
        var keyGetter = groupColumn.Getter;
        var getters = aggregates.Select(a => a.Column.Getter).ToArray();
        var groups = new Dictionary<object, Accumulator[]>();
        Accumulator[]? blank = null;
        var blankCount = 0L;
        var counts = new Dictionary<object, long>();

        for (var i = 0; i < items.Count; i++)
        {
            if ((i & 0xFFFF) == 0) cancellationToken.ThrowIfCancellationRequested();
            var item = items[i];
            var key = keyGetter(item);
            if (key is string { Length: 0 }) key = null;
            Accumulator[] accs;
            if (key is null)
            {
                accs = blank ??= NewAccumulators(aggregates);
                blankCount++;
            }
            else
            {
                if (!groups.TryGetValue(key, out accs!))
                {
                    accs = NewAccumulators(aggregates);
                    groups[key] = accs;
                    counts[key] = 0;
                }
                counts[key]++;
            }
            for (var a = 0; a < accs.Length; a++) accs[a].Add(getters[a](item));
        }

        var result = new List<GridGroupRow>(groups.Count + 1);
        foreach (var (key, accs) in groups) result.Add(new GridGroupRow(key, counts[key], ToDictionary(aggregates, accs)));
        if (blank is not null) result.Add(new GridGroupRow(null, blankCount, ToDictionary(aggregates, blank)));
        return result;
    }

    /// <summary>Orders group rows per the query (by key or by an aggregate) and returns one block.</summary>
    public static GridRowsResult Page(List<GridGroupRow> groups, GridQuery query)
    {
        var groupColumn = query.GroupColumn!;
        IOrderedEnumerable<GridGroupRow>? ordered = null;
        foreach (var sort in query.Sort)
        {
            Func<GridGroupRow, object?> selector;
            if (sort.Column == groupColumn) selector = g => g.Key;
            else if (query.Aggregates.Any(a => a.Column == sort.Column)) selector = g => g.Aggregates.GetValueOrDefault(sort.Column);
            else continue;
            ordered = ordered is null
                ? (sort.Descending ? groups.OrderByDescending(selector, ValueComparer.Instance) : groups.OrderBy(selector, ValueComparer.Instance))
                : (sort.Descending ? ordered.ThenByDescending(selector, ValueComparer.Instance) : ordered.ThenBy(selector, ValueComparer.Instance));
        }
        if (ordered is null || query.Sort.All(s => s.Column != groupColumn))
            ordered = ordered is null ? groups.OrderBy(g => g.Key, ValueComparer.Instance) : ordered.ThenBy(g => g.Key, ValueComparer.Instance);

        var block = ordered.Skip(query.StartRow).Take(query.Count).ToList();
        return GridRowsResult.FromGroups(block, groups.Count);
    }

    // ---- provider aggregate expressions ----------------------------------------------------------

    private static Expression Aggregate<T>(ParameterExpression g, LinqGridColumn<T> column, GridAggFunc func)
    {
        var x = Expression.Parameter(typeof(T), "x");
        var value = column.Bind(x);
        var t = column.NonNullableType;
        var nullable = column.ValueType != t;

        switch (func)
        {
            case GridAggFunc.Count:
                return Expression.Call(Method(nameof(Enumerable.LongCount), 1).MakeGenericMethod(typeof(T)), g);
            case GridAggFunc.Min:
            case GridAggFunc.Max:
            {
                // Generic Min/Max<TSource, TResult>; nullable results so empty/blank groups give null.
                var resultType = column.ValueType.IsValueType && !nullable ? typeof(Nullable<>).MakeGenericType(column.ValueType) : column.ValueType;
                var selector = Expression.Lambda(Expression.Convert(value, resultType), x);
                var method = EnumerableMethods.Single(m => m.Name == func.ToString() && m.GetGenericArguments().Length == 2 && m.GetParameters().Length == 2);
                return Expression.Call(method.MakeGenericMethod(typeof(T), resultType), g, selector);
            }
            case GridAggFunc.Sum:
            case GridAggFunc.Avg:
            {
                var numeric = t == typeof(decimal) ? typeof(decimal)
                    : t == typeof(double) || t == typeof(float) ? typeof(double)
                    : IsIntegral(t) ? (func == GridAggFunc.Sum ? typeof(long) : typeof(double))
                    : throw new GridQueryException($"Column '{column.Key}' is not numeric.");
                var selectorType = typeof(Nullable<>).MakeGenericType(numeric);
                var selector = Expression.Lambda(typeof(Func<,>).MakeGenericType(typeof(T), selectorType), Expression.Convert(value, selectorType), x);
                var name = func == GridAggFunc.Sum ? nameof(Enumerable.Sum) : nameof(Enumerable.Average);
                var method = EnumerableMethods.Single(m => m.Name == name && m.IsGenericMethodDefinition && m.GetParameters().Length == 2 &&
                    m.GetParameters()[1].ParameterType.GetGenericArguments()[1] == selectorType);
                return Expression.Call(method.MakeGenericMethod(typeof(T)), g, selector);
            }
            default:
                throw new GridQueryException($"Unsupported aggregate {func}.");
        }
    }

    private static MethodInfo Method(string name, int parameters) =>
        EnumerableMethods.Single(m => m.Name == name && m.GetParameters().Length == parameters);

    private static Expression Box(Expression e) => Expression.Convert(e, typeof(object));

    private static bool IsIntegral(Type t) =>
        t == typeof(int) || t == typeof(long) || t == typeof(short) || t == typeof(byte) ||
        t == typeof(uint) || t == typeof(ulong) || t == typeof(ushort) || t == typeof(sbyte);

    // ---- in-memory accumulation ------------------------------------------------------------------

    private static Accumulator[] NewAccumulators<T>(IReadOnlyList<(LinqGridColumn<T> Column, GridAggFunc Func)> aggregates) =>
        aggregates.Select(a => new Accumulator(a.Func, a.Column.NonNullableType)).ToArray();

    private static Dictionary<string, object?> ToDictionary<T>(IReadOnlyList<(LinqGridColumn<T> Column, GridAggFunc Func)> aggregates, Accumulator[] accs)
    {
        var d = new Dictionary<string, object?>(aggregates.Count);
        for (var i = 0; i < aggregates.Count; i++) d[aggregates[i].Column.Key] = accs[i].Result;
        return d;
    }

    private static GridGroupRow MergeBlank<T>(GridGroupRow a, GridGroupRow b, IReadOnlyList<(LinqGridColumn<T> Column, GridAggFunc Func)> aggregates)
    {
        var aggs = new Dictionary<string, object?>();
        foreach (var (column, func) in aggregates)
        {
            var va = a.Aggregates[column.Key];
            var vb = b.Aggregates[column.Key];
            aggs[column.Key] = (va, vb) switch
            {
                (null, _) => vb,
                (_, null) => va,
                _ => func switch
                {
                    GridAggFunc.Sum or GridAggFunc.Count => Add(va, vb),
                    GridAggFunc.Min => ValueComparer.Instance.Compare(va, vb) <= 0 ? va : vb,
                    GridAggFunc.Max => ValueComparer.Instance.Compare(va, vb) >= 0 ? va : vb,
                    _ => WeightedAverage(va, a.ChildCount, vb, b.ChildCount),
                },
            };
        }
        return new GridGroupRow(null, a.ChildCount + b.ChildCount, aggs);

        static object Add(object x, object y) => x switch
        {
            decimal d => d + Convert.ToDecimal(y),
            double d => d + Convert.ToDouble(y),
            _ => Convert.ToInt64(x) + Convert.ToInt64(y),
        };

        static object WeightedAverage(object x, long nx, object y, long ny) => x is decimal
            ? (Convert.ToDecimal(x) * nx + Convert.ToDecimal(y) * ny) / Math.Max(1, nx + ny)
            : (Convert.ToDouble(x) * nx + Convert.ToDouble(y) * ny) / Math.Max(1, nx + ny);
    }

    private sealed class Accumulator(GridAggFunc func, Type type)
    {
        private readonly bool _isDecimal = type == typeof(decimal);
        private readonly bool _isIntegral = IsIntegral(type);
        private decimal _decimalSum;
        private double _doubleSum;
        private long _count;
        private long _rows;
        private object? _extreme;

        public void Add(object? value)
        {
            _rows++;
            if (value is null) return;
            switch (func)
            {
                case GridAggFunc.Sum or GridAggFunc.Avg:
                    if (_isDecimal || _isIntegral) _decimalSum += Convert.ToDecimal(value);
                    else _doubleSum += Convert.ToDouble(value);
                    _count++;
                    break;
                case GridAggFunc.Min:
                    if (_extreme is null || ValueComparer.Instance.Compare(value, _extreme) < 0) _extreme = value;
                    break;
                case GridAggFunc.Max:
                    if (_extreme is null || ValueComparer.Instance.Compare(value, _extreme) > 0) _extreme = value;
                    break;
            }
        }

        public object? Result => func switch
        {
            GridAggFunc.Count => _rows,
            GridAggFunc.Min or GridAggFunc.Max => _extreme,
            GridAggFunc.Sum when _count == 0 => null,
            GridAggFunc.Sum => _isDecimal ? _decimalSum : _isIntegral ? (object)(long)_decimalSum : _doubleSum,
            _ when _count == 0 => null,
            _ => _isDecimal ? _decimalSum / _count : _isIntegral ? (double)(_decimalSum / _count) : _doubleSum / _count,
        };
    }
}

/// <summary>Orders boxed values of the same column: nulls first, strings case-insensitively, otherwise IComparable.</summary>
internal sealed class ValueComparer : IComparer<object?>
{
    public static ValueComparer Instance { get; } = new();

    public int Compare(object? x, object? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        if (x is string sx && y is string sy) return StringComparer.OrdinalIgnoreCase.Compare(sx, sy);
        if (x.GetType() != y.GetType() && x is IConvertible && y is IConvertible)
        {
            try { return Convert.ToDecimal(x).CompareTo(Convert.ToDecimal(y)); }
            catch (Exception) { /* fall through */ }
        }
        return Comparer<object>.Default.Compare(x, y);
    }
}
