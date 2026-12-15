using System.Linq.Expressions;
using System.Reflection;

namespace ServerGrid;

/// <summary>
/// A column of a LINQ-backed grid: its schema plus how to read the value from <typeparamref name="T"/> as an
/// expression (so it can be pushed into any IQueryable provider) and as a compiled getter (for in-memory work).
/// </summary>
public sealed class LinqGridColumn<T>
{
    private Func<T, object?>? _getter;

    internal LinqGridColumn(GridColumnSchema schema, LambdaExpression selector)
    {
        Schema = schema;
        Selector = selector;
        ValueType = selector.ReturnType;
    }

    public GridColumnSchema Schema { get; internal set; }
    public string Key => Schema.Key;
    public LambdaExpression Selector { get; }
    public Type ValueType { get; }
    public Type NonNullableType => Nullable.GetUnderlyingType(ValueType) ?? ValueType;
    public bool IsNullable => !ValueType.IsValueType || Nullable.GetUnderlyingType(ValueType) is not null;
    public bool IsText => NonNullableType == typeof(string);

    /// <summary>
    /// Compiled, boxing getter. Null-safe along member paths: <c>t =&gt; t.Trader.Name</c> gives null when
    /// <c>Trader</c> is null instead of throwing.
    /// </summary>
    public Func<T, object?> Getter => _getter ??= Expression.Lambda<Func<T, object?>>(
        NullSafeBox(Selector.Body, Selector.Parameters[0]), Selector.Parameters).Compile();

    /// <summary>
    /// Members of <typeparamref name="T"/> the selector reads (<c>t =&gt; t.Trader.Name</c> reads <c>Trader</c>). A
    /// member-init projection that assigns these is enough to evaluate the column, including navigations.
    /// </summary>
    internal IReadOnlyList<MemberInfo> RootMembers => _rootMembers ??= RootMemberCollector.Collect(Selector);
    private IReadOnlyList<MemberInfo>? _rootMembers;

    /// <summary>
    /// Whether the selector reads a member of an object of a type <paramref name="related"/> accepts, reached from the
    /// row (<c>t.Trader.Name</c> reads through <c>Trader</c>): in EF, whether it reads through a navigation.
    /// </summary>
    internal bool ReadsThrough(Func<Type, bool> related) => new RelatedReadFinder(Selector.Parameters[0], related).Find(Selector.Body);

    private sealed class RelatedReadFinder(ParameterExpression parameter, Func<Type, bool> related) : ExpressionVisitor
    {
        private bool _found;
        public bool Find(Expression body) { Visit(body); return _found; }

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression is MemberExpression inner && related(inner.Type) && RootOf(inner) == parameter)
                _found = true;
            return base.VisitMember(node);
        }

        private static Expression? RootOf(MemberExpression member)
        {
            Expression? node = member;
            while (node is MemberExpression m) node = m.Expression;
            return node;
        }
    }

    private static Expression NullSafeBox(Expression body, ParameterExpression parameter)
    {
        // Intermediate reference-typed members along the path (t.A, t.A.B for t.A.B.C), outermost first.
        var guards = new List<Expression>();
        var node = body is UnaryExpression { NodeType: ExpressionType.Convert } u ? u.Operand : body;
        for (var inner = (node as MemberExpression)?.Expression; inner is MemberExpression m; inner = m.Expression)
            if (!m.Type.IsValueType) guards.Insert(0, m);
        Expression boxed = Expression.Convert(body, typeof(object));
        if (guards.Count == 0) return boxed;
        var anyNull = guards.Select(g => (Expression)Expression.ReferenceEqual(g, Expression.Constant(null, g.Type))).Aggregate(Expression.OrElse);
        return Expression.Condition(anyNull, Expression.Constant(null, typeof(object)), boxed);
    }

    private sealed class RootMemberCollector(ParameterExpression parameter) : ExpressionVisitor
    {
        private readonly List<MemberInfo> _members = [];

        public static IReadOnlyList<MemberInfo> Collect(LambdaExpression selector)
        {
            var collector = new RootMemberCollector(selector.Parameters[0]);
            collector.Visit(selector.Body);
            return collector._members;
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression == parameter)
            {
                if (!_members.Contains(node.Member)) _members.Add(node.Member);
                return node;
            }
            return base.VisitMember(node);
        }
    }

    /// <summary>The selector body with its parameter replaced by <paramref name="row"/>.</summary>
    internal Expression Bind(ParameterExpression row) => ParameterReplacer.Replace(Selector.Body, Selector.Parameters[0], row);
}

/// <summary>The columns of a LINQ-backed grid, by key.</summary>
public sealed class GridColumnMap<T>
{
    private readonly Dictionary<string, LinqGridColumn<T>> _byKey;

    public GridColumnMap(IEnumerable<LinqGridColumn<T>> columns, string rowKey)
    {
        Columns = columns.ToList();
        _byKey = Columns.ToDictionary(c => c.Key, StringComparer.Ordinal);
        RowKey = _byKey.TryGetValue(rowKey, out var key) ? key
            : throw new InvalidOperationException($"Row key '{rowKey}' is not a column. Add it with .Column(...), hidden if you don't want to show it.");
    }

    public IReadOnlyList<LinqGridColumn<T>> Columns { get; }
    public LinqGridColumn<T> RowKey { get; }

    /// <summary>The column with key <paramref name="key"/>; an unknown key is a <see cref="GridQueryException"/>.</summary>
    public LinqGridColumn<T> this[string key] =>
        _byKey.TryGetValue(key, out var c) ? c : throw new GridQueryException($"Unknown column '{key}'.");

    public bool Contains(string key) => _byKey.ContainsKey(key);

    public IEnumerable<LinqGridColumn<T>> SearchableColumns => Columns.Where(c => c.Schema.Searchable && c.IsText);
}

/// <summary>Reads cell values from <typeparamref name="T"/> rows via compiled getters.</summary>
internal sealed class LinqRowAccessor<T>(GridColumnMap<T> columns) : IGridRowAccessor
{
    public object? GetValue(object row, string columnKey) => columns[columnKey].Getter((T)row);
}

internal sealed class ParameterReplacer(ParameterExpression from, Expression to) : ExpressionVisitor
{
    public static Expression Replace(Expression body, ParameterExpression from, Expression to) => new ParameterReplacer(from, to).Visit(body);

    protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
}

/// <summary>A grid's own quick search: replaces the default "contains", and ranks matches when there is no sort.</summary>
internal sealed class GridSearch<T>(Expression<Func<T, string, bool>> match, Expression<Func<T, string, double>>? rank)
{
    public bool Ranks => rank is not null;

    /// <summary>The match for <paramref name="row"/> and the search term (an expression: constant or parameter).</summary>
    public Expression Match(Expression row, Expression term) => Bind(match, row, term);

    public Expression Rank(Expression row, Expression term) => Bind(rank!, row, term);

    private static Expression Bind(LambdaExpression lambda, Expression row, Expression term) =>
        ParameterReplacer.Replace(ParameterReplacer.Replace(lambda.Body, lambda.Parameters[0], row), lambda.Parameters[1], term);
}
