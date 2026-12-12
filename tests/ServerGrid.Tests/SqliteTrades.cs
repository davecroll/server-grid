using System.Data.Common;
using Microsoft.Data.Sqlite;
using ServerGridSample.Data;

namespace ServerGrid.Tests;

/// <summary>
/// The test trades in a shared in-memory SQLite database with the sample's tables (traders, counterparties,
/// instruments, trades), for the raw-SQL source. Decimals are REAL, dates ISO text, enums integers.
/// </summary>
internal static class SqliteTrades
{
    private const string ConnectionString = "Data Source=servergrid-trades;Mode=Memory;Cache=Shared";
    private static readonly Lazy<SqliteConnection> KeepAlive = new(Create);

    public static async ValueTask<DbConnection> OpenAsync(GridContext context, CancellationToken cancellationToken)
    {
        _ = KeepAlive.Value; // the database lives as long as one connection is open
        var connection = new SqliteConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken);
        return connection;
    }

    private static SqliteConnection Create()
    {
        var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        Execute(connection, """
            CREATE TABLE traders (id INTEGER PRIMARY KEY, name TEXT NOT NULL);
            CREATE TABLE counterparties (id INTEGER PRIMARY KEY, name TEXT NOT NULL);
            CREATE TABLE instruments (id INTEGER PRIMARY KEY, ticker TEXT NOT NULL, name TEXT NOT NULL, currency TEXT NOT NULL);
            CREATE TABLE trades (
                id INTEGER PRIMARY KEY, trade_date TEXT NOT NULL, booked_at TEXT NOT NULL, trader_id INTEGER NOT NULL,
                desk TEXT NOT NULL, region TEXT NOT NULL, counterparty_id INTEGER NOT NULL, instrument_id INTEGER NOT NULL,
                side INTEGER NOT NULL, quantity INTEGER NOT NULL, price REAL NOT NULL, notional REAL NOT NULL,
                status INTEGER NOT NULL, is_settled INTEGER NOT NULL, commission REAL, notes TEXT);
            """);
        using var transaction = connection.BeginTransaction();
        var data = TestGrids.Data;
        Insert(connection, "INSERT INTO traders VALUES (@a, @b)", data.Traders, t => [t.Id, t.Name]);
        Insert(connection, "INSERT INTO counterparties VALUES (@a, @b)", data.Counterparties, c => [c.Id, c.Name]);
        Insert(connection, "INSERT INTO instruments VALUES (@a, @b, @c, @d)", data.Instruments, i => [i.Id, i.Ticker, i.Name, i.Currency]);
        Insert(connection, "INSERT INTO trades VALUES (@a, @b, @c, @d, @e, @f, @g, @h, @i, @j, @k, @l, @m, @n, @o, @p)", data.Trades, t =>
        [
            t.Id, t.TradeDate, t.BookedAt, t.TraderId, t.Desk, t.Region, t.CounterpartyId, t.InstrumentId,
            (int)t.Side, t.Quantity, t.Price, t.Notional, (int)t.Status, t.IsSettled, t.Commission, t.Notes,
        ]);
        transaction.Commit();
        return connection;
    }

    private static void Insert<TRow>(SqliteConnection connection, string sql, IEnumerable<TRow> rows, Func<TRow, object?[]> values)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        var names = System.Text.RegularExpressions.Regex.Matches(sql, "@[a-z]").Select(m => m.Value).ToArray();
        var parameters = names.Select(n => command.Parameters.Add(new SqliteParameter { ParameterName = n })).ToArray();
        foreach (var row in rows)
        {
            var v = values(row);
            for (var i = 0; i < parameters.Length; i++)
                parameters[i].Value = v[i] switch { null => DBNull.Value, decimal d => (double)d, var x => x };
            command.ExecuteNonQuery();
        }
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
