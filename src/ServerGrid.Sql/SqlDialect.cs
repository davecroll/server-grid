using System.Data.Common;
using System.Text;

namespace ServerGrid.Sql;

/// <summary>
/// The SQL that differs between databases. Built in: <see cref="PostgreSql"/> and <see cref="Sqlite"/>. Subclass it
/// for others (e.g. SQL Server needs <c>OFFSET ... FETCH</c> paging and <c>[brackets]</c>).
/// </summary>
public class SqlDialect
{
    /// <summary>PostgreSQL: <c>ILIKE</c> for case-insensitive matching, <c>LIMIT/OFFSET</c> paging.</summary>
    public static SqlDialect PostgreSql { get; } = new("ILIKE", lowerCaseLike: false);

    /// <summary>SQLite: <c>LIKE</c> (case-insensitive for ASCII), <c>LIMIT/OFFSET</c> paging.</summary>
    public static SqlDialect Sqlite { get; } = new("LIKE", lowerCaseLike: false);

    private readonly string _likeOperator;
    private readonly bool _lowerCaseLike;

    /// <param name="likeOperator">Case-insensitive pattern operator (ILIKE), or LIKE.</param>
    /// <param name="lowerCaseLike">Lower-case both sides of LIKE (for databases where LIKE is case-sensitive).</param>
    public SqlDialect(string likeOperator = "LIKE", bool lowerCaseLike = true)
    {
        _likeOperator = likeOperator;
        _lowerCaseLike = lowerCaseLike;
    }

    /// <summary>Picks a built-in dialect from the connection type, or null.</summary>
    public static SqlDialect? For(DbConnection connection) => connection.GetType().FullName switch
    {
        { } n when n.StartsWith("Npgsql.", StringComparison.Ordinal) => PostgreSql,
        { } n when n.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) => Sqlite,
        _ => null,
    };

    public virtual string QuoteIdentifier(string name) => "\"" + name.Replace("\"", "\"\"") + "\"";

    /// <summary>A case-insensitive pattern match with <c>\</c> as the escape character.</summary>
    public virtual string Like(string expression, string pattern) => _lowerCaseLike
        ? $"lower({expression}) LIKE lower({pattern}) ESCAPE '\\'"
        : $"{expression} {_likeOperator} {pattern} ESCAPE '\\'";

    /// <summary>Appends paging to a query that already has an ORDER BY.</summary>
    public virtual void AppendPaging(StringBuilder sql, string take, string? skip)
    {
        sql.Append(" LIMIT ").Append(take);
        if (skip is not null) sql.Append(" OFFSET ").Append(skip);
    }
}
