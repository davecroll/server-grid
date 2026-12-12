using System.Linq.Expressions;
using System.Reflection;

namespace ServerGrid.Linq;

/// <summary>
/// Replaces equal strings in text columns with one shared instance when rows are loaded into memory. Rows from a
/// database repeat the same desk, region or trader name thousands of times, each as its own string; sharing them
/// typically cuts the memory of an in-memory grid by half or more.
/// </summary>
internal sealed class StringSharing<T>
{
    private readonly Action<T, Func<string, string>>[] _share;

    public StringSharing(GridColumnMap<T> columns) =>
        _share = columns.Columns.Where(c => c.IsText).Select(c => Compile(c.Selector)).OfType<Action<T, Func<string, string>>>().ToArray();

    public void Apply(IReadOnlyList<T> rows)
    {
        if (_share.Length == 0) return;
        var pool = new Dictionary<string, string>(StringComparer.Ordinal);
        string Shared(string value)
        {
            if (pool.TryGetValue(value, out var existing)) return existing;
            pool[value] = value;
            return value;
        }
        foreach (var row in rows)
            if (row is not null)
                foreach (var share in _share) share(row, Shared);
    }

    /// <summary>
    /// For <c>t =&gt; t.A.B.Name</c> where Name is a settable string property or field:
    /// <c>(t, pool) =&gt; { if (t.A != null &amp;&amp; t.A.B != null &amp;&amp; t.A.B.Name != null) t.A.B.Name = pool(t.A.B.Name); }</c>.
    /// Null for anything else (computed columns, read-only members).
    /// </summary>
    private static Action<T, Func<string, string>>? Compile(LambdaExpression selector)
    {
        if (selector.Body is not MemberExpression { Member: PropertyInfo { CanWrite: true } or FieldInfo { IsInitOnly: false } } leaf) return null;
        var guards = new List<Expression>();
        for (var node = leaf.Expression; node is not ParameterExpression; node = ((MemberExpression)node).Expression)
        {
            if (node is not MemberExpression member) return null;
            if (!member.Type.IsValueType) guards.Insert(0, member);
            else return null; // a struct along the path would be copied: assigning to it does nothing
        }

        var row = selector.Parameters[0];
        var pool = Expression.Parameter(typeof(Func<string, string>), "pool");
        guards.Add(leaf);
        var notNull = guards.Select(g => (Expression)Expression.NotEqual(g, Expression.Constant(null, g.Type))).Aggregate(Expression.AndAlso);
        var assign = Expression.Assign(leaf, Expression.Invoke(pool, leaf));
        return Expression.Lambda<Action<T, Func<string, string>>>(Expression.IfThen(notNull, assign), row, pool).Compile();
    }
}
