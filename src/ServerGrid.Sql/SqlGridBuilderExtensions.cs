using System.Data.Common;

namespace ServerGrid.Sql;

public static class SqlGridBuilderExtensions
{
    /// <summary>
    /// Serves the grid from a SQL query through plain ADO.NET. The query returns one column per grid column, named by
    /// the column key (e.g. <c>t.trade_date AS "tradeDate"</c>); filtering, sorting, paging, grouping and value lists
    /// are added around it as a subquery (<c>SELECT ... FROM (your query) AS g WHERE ...</c>), with every value sent as
    /// a parameter. Each result row becomes a <typeparamref name="T"/> by writing every column's value to the member
    /// its selector reads (<c>t =&gt; t.Trader.Name</c> creates the <c>Trader</c>); positional records are created
    /// through their constructor. Use the overload with a read function for rows this cannot build.
    /// </summary>
    /// <param name="database">Where connections come from, e.g. an <c>NpgsqlDataSource</c>.</param>
    public static GridBuilder<T> FromSql<T>(this GridBuilder<T> grid, DbDataSource database, string sql, Action<SqlGridOptions>? configure = null) =>
        grid.FromSql(database, sql, read: null, configure);

    /// <summary>As above, with your own mapper: <paramref name="read"/> turns one result row into a <typeparamref name="T"/>.</summary>
    public static GridBuilder<T> FromSql<T>(this GridBuilder<T> grid, DbDataSource database, string sql, Func<DbDataReader, T>? read, Action<SqlGridOptions>? configure = null)
    {
        var options = Configure(configure);
        if (options.Dialect is null)
        {
            using var connection = database.CreateConnection(); // not opened: only its type is needed
            if (SqlDialect.For(connection) is null)
                throw new InvalidOperationException(
                    $"Grid '{grid.Id}': ServerGrid.Sql has no built-in dialect for {connection.GetType().Name}. Set options.Dialect to a SqlDialect for your database.");
        }
        return grid.FromSql((_, cancellationToken) => database.OpenConnectionAsync(cancellationToken), sql, read, options);
    }

    /// <summary>
    /// As above, opening connections yourself (per caller, e.g. a database per tenant). The connection is disposed
    /// after each call. Without a <c>DbDataSource</c> the dialect is found from the first connection, so an unknown
    /// database fails on the first request instead of at startup unless <see cref="SqlGridOptions.Dialect"/> is set.
    /// </summary>
    public static GridBuilder<T> FromSql<T>(this GridBuilder<T> grid, Func<GridContext, CancellationToken, ValueTask<DbConnection>> openConnection,
        string sql, Action<SqlGridOptions>? configure = null) =>
        grid.FromSql(openConnection, sql, read: null, Configure(configure));

    /// <summary>As above, with your own mapper: <paramref name="read"/> turns one result row into a <typeparamref name="T"/>.</summary>
    public static GridBuilder<T> FromSql<T>(this GridBuilder<T> grid, Func<GridContext, CancellationToken, ValueTask<DbConnection>> openConnection,
        string sql, Func<DbDataReader, T>? read, Action<SqlGridOptions>? configure = null) =>
        grid.FromSql(openConnection, sql, read, Configure(configure));

    private static GridBuilder<T> FromSql<T>(this GridBuilder<T> grid, Func<GridContext, CancellationToken, ValueTask<DbConnection>> openConnection,
        string sql, Func<DbDataReader, T>? read, SqlGridOptions options) =>
        grid.FromSource((columns, _) => new SqlGridDataSource<T>(columns, openConnection, sql, read ?? SqlRowMapper.Create(columns, grid.Id), options),
            canLoadAll: true, customSearch: options.Search is not null);

    private static SqlGridOptions Configure(Action<SqlGridOptions>? configure)
    {
        var options = new SqlGridOptions();
        configure?.Invoke(options);
        return options;
    }
}
