using System.Data.Common;
using System.Linq.Expressions;
using System.Reflection;

namespace ServerGrid.Sql;

/// <summary>
/// The row mapper <c>FromSql</c> uses when none is given: each column's value, read by its key, is written to the member
/// path its selector reads (<c>t =&gt; t.Trader.Name</c> creates the <c>Trader</c> and sets its <c>Name</c>). Rows are
/// created with a parameterless constructor, or with the constructor whose parameters match top-level columns by name
/// (positional records). Built when the grid is built, so a row type it cannot fill stops the app at startup.
/// </summary>
internal static class SqlRowMapper
{
    private static readonly MethodInfo ReadMethod = typeof(SqlRowMapper).GetMethod(nameof(Read), BindingFlags.NonPublic | BindingFlags.Static)!;

    public static Func<DbDataReader, T> Create<T>(GridColumnMap<T> columns, string gridId)
    {
        var paths = new List<(string Key, MemberInfo[] Path)>();
        foreach (var column in columns.Columns)
        {
            var path = MemberPath(column.Selector)
                ?? throw new InvalidOperationException(
                    $"Grid '{gridId}': column '{column.Key}' is computed ({column.Selector}), so FromSql cannot fill its row from the query's columns. " +
                    "Pass a read function to FromSql, or select the computed value as a column of its own.");
            paths.Add((column.Key, path));
        }

        var reader = Expression.Parameter(typeof(DbDataReader), "reader");
        var grid = Expression.Constant(gridId);
        Expression ReadValue(string key, Type type) =>
            Expression.Convert(Expression.Call(ReadMethod, reader, Expression.Constant(key), Expression.Constant(type, typeof(Type)), grid), type);

        // Constructor: parameterless, else the public one whose parameters all name top-level columns (most parameters wins).
        var topLevel = paths.Where(p => p.Path.Length == 1).GroupBy(p => p.Path[0].Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var constructor = typeof(T).GetConstructor(Type.EmptyTypes)
            ?? typeof(T).GetConstructors().Where(c => c.GetParameters().All(p => p.Name is not null && topLevel.ContainsKey(p.Name)))
                .OrderByDescending(c => c.GetParameters().Length).FirstOrDefault()
            ?? throw new InvalidOperationException(
                $"Grid '{gridId}': FromSql cannot create {typeof(T).Name} rows: it has no parameterless constructor and no constructor whose parameters " +
                "are all columns. Pass a read function to FromSql.");
        var bound = constructor.GetParameters().Select(p => topLevel[p.Name!]).ToList();

        var row = Expression.Variable(typeof(T), "row");
        var body = new List<Expression>
        {
            Expression.Assign(row, Expression.New(constructor, constructor.GetParameters().Select(p => ReadValue(topLevel[p.Name!].Key, p.ParameterType)))),
        };
        var variables = new List<ParameterExpression> { row };
        Assign(row, paths.Where(p => !bound.Any(b => b.Key == p.Key)).Select(p => (p.Key, (ReadOnlyMemory<MemberInfo>)p.Path)).ToList());
        body.Add(row);
        return Expression.Lambda<Func<DbDataReader, T>>(Expression.Block(variables, body), reader).Compile();

        // Writes each value to its member path under target, creating each intermediate object once.
        void Assign(Expression target, List<(string Key, ReadOnlyMemory<MemberInfo> Path)> values)
        {
            foreach (var group in values.GroupBy(v => v.Path.Span[0]))
            {
                var member = group.Key;
                var memberType = MemberType(member);
                if (!Writable(member))
                    throw new InvalidOperationException(
                        $"Grid '{gridId}': FromSql cannot set {member.DeclaringType!.Name}.{member.Name} (column '{group.First().Key}'): it is read-only. " +
                        "Make it settable (init is fine) or pass a read function to FromSql.");
                var access = Expression.MakeMemberAccess(target, member);
                foreach (var (key, _) in group.Where(v => v.Path.Length == 1))
                    body.Add(Expression.Assign(access, ReadValue(key, memberType)));

                var nested = group.Where(v => v.Path.Length > 1).Select(v => (v.Key, v.Path[1..])).ToList();
                if (nested.Count == 0) continue;
                if (memberType.GetConstructor(Type.EmptyTypes) is null)
                    throw new InvalidOperationException(
                        $"Grid '{gridId}': FromSql cannot create the {memberType.Name} that column '{nested[0].Key}' reads through: it has no parameterless constructor. " +
                        "Pass a read function to FromSql.");
                var child = Expression.Variable(memberType, member.Name);
                variables.Add(child);
                body.Add(Expression.Assign(child, Expression.New(memberType)));
                Assign(child, nested);
                body.Add(Expression.Assign(access, child));
            }
        }
    }

    /// <summary>The members from the row parameter to the value (<c>t.Trader.Name</c> → [Trader, Name]), or null when the selector computes its value.</summary>
    private static MemberInfo[]? MemberPath(LambdaExpression selector)
    {
        var path = new List<MemberInfo>();
        var node = selector.Body;
        while (true)
        {
            while (node is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert) node = convert.Operand;
            if (node == selector.Parameters[0]) break;
            if (node is not MemberExpression { Member: PropertyInfo or FieldInfo } member) return null;
            path.Insert(0, member.Member);
            node = member.Expression;
        }
        return path.Count == 0 ? null : [.. path];
    }

    private static Type MemberType(MemberInfo member) => member switch
    {
        PropertyInfo p => p.PropertyType,
        FieldInfo f => f.FieldType,
        _ => throw new NotSupportedException(member.ToString()),
    };

    private static bool Writable(MemberInfo member) => member switch
    {
        PropertyInfo p => p.SetMethod is { IsPublic: true },
        FieldInfo f => f.IsPublic && !f.IsInitOnly,
        _ => false,
    };

    private static object? Read(DbDataReader reader, string key, Type type, string gridId)
    {
        int ordinal;
        try
        {
            ordinal = reader.GetOrdinal(key);
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException) // providers differ
        {
            throw new InvalidOperationException(
                $"Grid '{gridId}': the query returns no column named '{key}'. Name each grid column's value by its key, e.g. AS \"{key}\".");
        }
        var value = reader.IsDBNull(ordinal) ? null : GridValueConverter.Convert(reader.GetValue(ordinal), type);
        return value ?? (type.IsValueType && Nullable.GetUnderlyingType(type) is null ? Activator.CreateInstance(type) : null);
    }
}
