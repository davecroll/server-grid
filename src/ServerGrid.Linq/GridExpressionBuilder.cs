using System.Collections;
using System.Linq.Expressions;
using System.Reflection;

namespace ServerGrid.Linq;

/// <summary>Whether expressions will be compiled and run in memory or translated by a query provider.</summary>
public enum ExpressionTarget
{
    /// <summary>LINQ-to-Objects: constants inline, hash sets for value lists.</summary>
    InMemory,
    /// <summary>IQueryable providers (EF Core): values wrapped as closure members so they become SQL parameters
    /// (keeps the provider's query cache small), arrays for value lists (translated to IN / = ANY).</summary>
    Provider,
}

/// <summary>
/// Turns a normalised <see cref="GridQuery"/> into expression trees over <typeparamref name="T"/>. Because the output
/// is expressions (not delegates) the same code serves in-memory arrays and any IQueryable provider.
/// </summary>
public sealed class GridExpressionBuilder<T>(GridColumnMap<T> columns, IStringMatcher matcher, ExpressionTarget target)
{
    private readonly GridSearch<T>? _search;

    internal GridExpressionBuilder(GridColumnMap<T> columns, IStringMatcher matcher, ExpressionTarget target, GridSearch<T>? search)
        : this(columns, matcher, target) => _search = search;

    internal bool Ranks => _search is { Ranks: true };

    private static readonly MethodInfo StringIsNullOrEmpty = typeof(string).GetMethod(nameof(string.IsNullOrEmpty), [typeof(string)])!;
    private static readonly MethodInfo EnumerableContains = typeof(Enumerable).GetMethods()
        .Single(m => m.Name == nameof(Enumerable.Contains) && m.GetParameters().Length == 2);

    public GridColumnMap<T> Columns => columns;

    /// <summary>Row predicate for a filter plus quick search, or null when nothing filters.</summary>
    public Expression<Func<T, bool>>? BuildPredicate(GridFilter? filter, string? quickSearch)
    {
        var row = Expression.Parameter(typeof(T), "row");
        Expression? body = filter is null ? null : Build(filter, row);

        if (!string.IsNullOrWhiteSpace(quickSearch))
        {
            // The grid's own search replaces the default: "contains" on any quick-searchable column.
            Expression? any = null;
            if (_search is not null)
            {
                any = _search.Match(row, Parameter(quickSearch.Trim(), typeof(string)));
            }
            else
            {
                foreach (var column in columns.QuickSearchColumns)
                {
                    var member = column.Bind(row);
                    var test = Expression.AndAlso(NotNull(member), matcher.Build(member, quickSearch.Trim(), StringMatchKind.Contains, Parameter));
                    any = any is null ? test : Expression.OrElse(any, test);
                }
            }
            body = And(body, any ?? Expression.Constant(false));
        }

        return body is null ? null : Expression.Lambda<Func<T, bool>>(body, row);
    }

    /// <summary>
    /// Applies OrderBy/ThenBy for each sort. With <paramref name="rowKeyTieBreaker"/> the row key is appended so that
    /// Skip/Take paging is deterministic on databases. <paramref name="stringComparer"/> applies to string columns (in-memory only).
    /// When there is a quick search but no sort, and the grid's search ranks matches, rows are ordered by rank, best first.
    /// </summary>
    public IQueryable<T> ApplySort(IQueryable<T> source, IReadOnlyList<GridSort> sorts, bool rowKeyTieBreaker, IComparer<string>? stringComparer = null, string? quickSearch = null)
    {
        var all = sorts.ToList();
        if (rowKeyTieBreaker && columns.RowKey is { } key && all.All(s => s.Column != key.Key)) all.Add(new GridSort(key.Key));

        var first = true;
        if (sorts.Count == 0 && !string.IsNullOrWhiteSpace(quickSearch) && _search is { Ranks: true })
        {
            var row = Expression.Parameter(typeof(T), "row");
            var rank = Expression.Lambda<Func<T, double>>(_search.Rank(row, Parameter(quickSearch.Trim(), typeof(string))), row);
            source = source.OrderByDescending(rank);
            first = false;
        }
        foreach (var sort in all)
        {
            var column = columns[sort.Column];
            var method = (first, sort.Descending) switch
            {
                (true, false) => nameof(Queryable.OrderBy),
                (true, true) => nameof(Queryable.OrderByDescending),
                (false, false) => nameof(Queryable.ThenBy),
                (false, true) => nameof(Queryable.ThenByDescending),
            };
            Type[] typeArgs = [typeof(T), column.ValueType];
            var call = column.IsText && stringComparer is not null
                ? Expression.Call(typeof(Queryable), method, typeArgs, source.Expression, Expression.Quote(column.Selector), Expression.Constant(stringComparer, typeof(IComparer<string>)))
                : Expression.Call(typeof(Queryable), method, typeArgs, source.Expression, Expression.Quote(column.Selector));
            source = source.Provider.CreateQuery<T>(call);
            first = false;
        }
        return source;
    }

    /// <summary>A value as an expression: inline constant in memory, parameterisable closure member for providers.</summary>
    public Expression Parameter(object? value, Type type)
    {
        if (target == ExpressionTarget.InMemory) return Expression.Constant(value, type);
        var holder = Activator.CreateInstance(typeof(ValueHolder<>).MakeGenericType(type), value)!;
        return Expression.Field(Expression.Constant(holder), nameof(ValueHolder<object>.Value));
    }

    private Expression Build(GridFilter filter, ParameterExpression row) => filter switch
    {
        AndFilter and => and.Filters.Select(f => Build(f, row)).Aggregate(Expression.AndAlso),
        OrFilter or => or.Filters.Select(f => Build(f, row)).Aggregate(Expression.OrElse),
        ConditionFilter c => BuildCondition(columns[c.Column], c, row),
        SetFilter s => BuildSet(columns[s.Column], s, row),
        _ => throw new NotSupportedException($"Unknown filter type {filter.GetType().Name}."),
    };

    private Expression BuildCondition(LinqGridColumn<T> column, ConditionFilter filter, ParameterExpression row)
    {
        var member = column.Bind(row);
        var op = filter.Operator;

        if (op is FilterOperator.IsEmpty or FilterOperator.IsNotEmpty)
        {
            var isEmpty = IsBlank(column, member);
            return op == FilterOperator.IsEmpty ? isEmpty : Expression.Not(isEmpty);
        }

        if (column.IsText)
        {
            var term = Convert.ToString(filter.Value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
            var kind = op switch
            {
                FilterOperator.Contains or FilterOperator.NotContains => StringMatchKind.Contains,
                FilterOperator.StartsWith => StringMatchKind.StartsWith,
                FilterOperator.EndsWith => StringMatchKind.EndsWith,
                FilterOperator.EqualTo or FilterOperator.NotEqualTo => StringMatchKind.Equals,
                _ => throw new GridQueryException($"Operator {op} is not valid for text column '{column.Key}'."),
            };
            var positive = Expression.AndAlso(NotNull(member), matcher.Build(member, term, kind, Parameter));
            return op is FilterOperator.NotContains or FilterOperator.NotEqualTo ? Expression.Not(positive) : positive;
        }

        // A date-only operand against a timestamp column means "that whole day".
        if (filter.Value is DateOnly || filter.Value2 is DateOnly)
        {
            if (column.NonNullableType == typeof(DateTime) || column.NonNullableType == typeof(DateTimeOffset))
                return BuildDayRange(column, member, filter);
        }

        var left = member;
        var operandType = column.ValueType;
        if (column.NonNullableType.IsEnum)
        {
            // Relational operators are not defined on enums; compare on the underlying integral type.
            var underlying = Enum.GetUnderlyingType(column.NonNullableType);
            operandType = column.IsNullable ? typeof(Nullable<>).MakeGenericType(underlying) : underlying;
            left = Expression.Convert(member, operandType);
        }

        Expression Operand(object? raw)
        {
            var value = GridValueConverter.Convert(raw, column.NonNullableType);
            if (column.NonNullableType.IsEnum) value = Convert.ChangeType(value, Enum.GetUnderlyingType(column.NonNullableType), System.Globalization.CultureInfo.InvariantCulture);
            return Parameter(value, operandType);
        }

        if (filter.Value is null && op != FilterOperator.Between) return Expression.Constant(true);
        return op switch
        {
            FilterOperator.EqualTo => Expression.Equal(left, Operand(filter.Value)),
            FilterOperator.NotEqualTo => Expression.NotEqual(left, Operand(filter.Value)),
            FilterOperator.GreaterThan => Expression.GreaterThan(left, Operand(filter.Value)),
            FilterOperator.GreaterThanOrEqual => Expression.GreaterThanOrEqual(left, Operand(filter.Value)),
            FilterOperator.LessThan => Expression.LessThan(left, Operand(filter.Value)),
            FilterOperator.LessThanOrEqual => Expression.LessThanOrEqual(left, Operand(filter.Value)),
            FilterOperator.Between => (filter.Value, filter.Value2) switch
            {
                (null, null) => Expression.Constant(true),
                (null, var hi) => Expression.LessThanOrEqual(left, Operand(hi)),
                (var lo, null) => Expression.GreaterThanOrEqual(left, Operand(lo)),
                var (lo, hi) => Expression.AndAlso(Expression.GreaterThanOrEqual(left, Operand(lo)), Expression.LessThanOrEqual(left, Operand(hi))),
            },
            _ => throw new GridQueryException($"Operator {op} is not valid for column '{column.Key}'."),
        };
    }

    private Expression BuildDayRange(LinqGridColumn<T> column, Expression member, ConditionFilter filter)
    {
        Expression Start(object? v) => Boundary(v, 0);
        Expression Next(object? v) => Boundary(v, 1);
        Expression Boundary(object? v, int addDays)
        {
            var day = v switch
            {
                DateOnly d => d,
                DateTime dt => DateOnly.FromDateTime(dt),
                _ => DateOnly.Parse(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)!, System.Globalization.CultureInfo.InvariantCulture),
            };
            var start = day.AddDays(addDays).ToDateTime(TimeOnly.MinValue);
            object value = column.NonNullableType == typeof(DateTimeOffset) ? (object)new DateTimeOffset(start, TimeSpan.Zero) : (object)start;
            return Parameter(value, column.ValueType);
        }

        var v1 = filter.Value;
        var inDay = v1 is null ? (Expression)Expression.Constant(true)
            : Expression.AndAlso(Expression.GreaterThanOrEqual(member, Start(v1)), Expression.LessThan(member, Next(v1)));
        return filter.Operator switch
        {
            FilterOperator.EqualTo => inDay,
            FilterOperator.NotEqualTo => Expression.Not(inDay),
            FilterOperator.GreaterThan => Expression.GreaterThanOrEqual(member, Next(v1)),
            FilterOperator.GreaterThanOrEqual => Expression.GreaterThanOrEqual(member, Start(v1)),
            FilterOperator.LessThan => Expression.LessThan(member, Start(v1)),
            FilterOperator.LessThanOrEqual => Expression.LessThan(member, Next(v1)),
            FilterOperator.Between => (filter.Value, filter.Value2) switch
            {
                (null, null) => Expression.Constant(true),
                (null, var hi) => Expression.LessThan(member, Next(hi)),
                (var lo, null) => Expression.GreaterThanOrEqual(member, Start(lo)),
                var (lo, hi) => Expression.AndAlso(Expression.GreaterThanOrEqual(member, Start(lo)), Expression.LessThan(member, Next(hi))),
            },
            _ => throw new GridQueryException($"Operator {filter.Operator} is not valid for column '{column.Key}'."),
        };
    }

    private Expression BuildSet(LinqGridColumn<T> column, SetFilter filter, ParameterExpression row)
    {
        var member = column.Bind(row);
        var includesBlank = filter.Values.Any(v => v is null || v is string { Length: 0 });
        var concrete = filter.Values
            .Where(v => v is not null && v is not string { Length: 0 })
            .Select(v => GridValueConverter.Convert(v, column.NonNullableType)!)
            .Distinct()
            .ToList();

        Expression? test = null;
        if (concrete.Count > 0)
        {
            var elementType = column.NonNullableType;
            var containsMethod = EnumerableContains.MakeGenericMethod(elementType);
            var collection = target == ExpressionTarget.InMemory ? MakeTypedSet(elementType, concrete) : MakeTypedArray(elementType, concrete);
            var collectionType = target == ExpressionTarget.InMemory ? typeof(IEnumerable<>).MakeGenericType(elementType) : elementType.MakeArrayType();
            var values = Parameter(collection, collectionType);

            if (column.ValueType != elementType)
            {
                // Nullable<T>: row.Prop.HasValue && values.Contains(row.Prop.Value)
                test = Expression.AndAlso(Expression.Property(member, "HasValue"),
                    Expression.Call(containsMethod, values, Expression.Property(member, "Value")));
            }
            else
            {
                var contains = Expression.Call(containsMethod, values, member);
                test = column.IsNullable ? Expression.AndAlso(NotNull(member), contains) : contains;
            }
        }

        if (includesBlank && column.IsNullable)
        {
            var blank = IsBlank(column, member);
            test = test is null ? blank : Expression.OrElse(test, blank);
        }

        test ??= Expression.Constant(false);
        return filter.Exclude ? Expression.Not(test) : test;
    }

    private static Expression IsBlank(LinqGridColumn<T> column, Expression member) =>
        column.IsText ? Expression.Call(StringIsNullOrEmpty, member)
        : column.IsNullable ? Expression.Equal(member, Expression.Constant(null, column.ValueType))
        : Expression.Constant(false);

    private static Expression NotNull(Expression member) =>
        member.Type.IsValueType && Nullable.GetUnderlyingType(member.Type) is null
            ? Expression.Constant(true)
            : Expression.NotEqual(member, Expression.Constant(null, member.Type));

    private static Expression And(Expression? left, Expression? right) =>
        left is null ? right! : right is null ? left : Expression.AndAlso(left, right);

    private static object MakeTypedSet(Type elementType, IEnumerable<object> values)
    {
        var set = (IEnumerable)Activator.CreateInstance(typeof(HashSet<>).MakeGenericType(elementType))!;
        var add = set.GetType().GetMethod("Add")!;
        foreach (var v in values) add.Invoke(set, [v]);
        return set;
    }

    private static Array MakeTypedArray(Type elementType, IReadOnlyList<object> values)
    {
        var array = Array.CreateInstance(elementType, values.Count);
        for (var i = 0; i < values.Count; i++) array.SetValue(values[i], i);
        return array;
    }
}

/// <summary>Closure-like holder; providers treat member access on a constant as a query parameter.</summary>
internal sealed class ValueHolder<TValue>(TValue value)
{
    public readonly TValue Value = value;
}
