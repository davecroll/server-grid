using System.Data.Common;
using ServerGrid.Linq;

namespace ServerGrid.Sql;

public static class SqlGridBuilderExtensions
{
    /// <summary>
    /// Serves the grid from a SQL query through plain ADO.NET. The query returns one column per grid column, named by
    /// the column key (e.g. <c>t.trade_date AS "tradeDate"</c>); filtering, sorting, paging, grouping and value lists
    /// are added around it as a subquery (<c>SELECT ... FROM (your query) AS g WHERE ...</c>), with every value sent as
    /// a parameter. <paramref name="read"/> turns one result row into a <typeparamref name="T"/>.
    /// </summary>
    /// <param name="database">Where connections come from, e.g. an <c>NpgsqlDataSource</c>.</param>
    public static GridBuilder<T> FromSql<T>(this GridBuilder<T> grid, DbDataSource database, string sql, Func<DbDataReader, T> read, Action<SqlGridOptions>? configure = null) =>
        grid.FromSql((_, cancellationToken) => database.OpenConnectionAsync(cancellationToken), sql, read, configure);

    /// <summary>As above, opening connections yourself (per caller, e.g. a database per tenant). The connection is disposed after each call.</summary>
    public static GridBuilder<T> FromSql<T>(this GridBuilder<T> grid, Func<GridContext, CancellationToken, ValueTask<DbConnection>> openConnection,
        string sql, Func<DbDataReader, T> read, Action<SqlGridOptions>? configure = null)
    {
        var options = new SqlGridOptions();
        configure?.Invoke(options);
        return grid.FromSource((columns, _) => new SqlGridDataSource<T>(columns, openConnection, sql, read, options), cacheable: true, customSearch: options.Search is not null);
    }
}
