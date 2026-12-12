using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace ServerGridSample.Data;

/// <summary>Wiring for the sample's Postgres database: connection (from Aspire), DbContext factory and seeding.</summary>
public static class TradesDatabase
{
    /// <summary>
    /// Registers the Aspire-managed Postgres connection ("tradesdb"), a pooled <see cref="TradesDb"/> factory (grids create
    /// a short-lived context per call), and a startup seeder that fills an empty table.
    /// </summary>
    public static IHostApplicationBuilder AddTradesDatabase(this IHostApplicationBuilder builder)
    {
        builder.AddNpgsqlDataSource("tradesdb");
        builder.Services.AddPooledDbContextFactory<TradesDb>((sp, options) =>
            options.UseNpgsql(sp.GetRequiredService<NpgsqlDataSource>()));
        builder.Services.AddSingleton<TraderDirectory>();
        builder.Services.AddHostedService<TradesSeeder>();
        return builder;
    }

    public const string TraderNameTrigramIndex = "ix_traders_name_trgm";
}

/// <summary>
/// Creates the schema and bulk-loads generated data (binary COPY) when it is empty. Runs before the app serves requests.
/// A database from an older version of the sample (one flat <c>trades</c> table) is rebuilt.
/// </summary>
internal sealed class TradesSeeder(IDbContextFactory<TradesDb> factory, NpgsqlDataSource dataSource, IConfiguration configuration, ILogger<TradesSeeder> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var db = await factory.CreateDbContextAsync(cancellationToken);
        await db.Database.EnsureCreatedAsync(cancellationToken); // creates the database and tables when there is none
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);

        if (!await TableExistsAsync(connection, "traders", cancellationToken))
        {
            await ExecuteAsync(connection, "DROP TABLE IF EXISTS trades CASCADE", cancellationToken);
            await db.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(cancellationToken);
            logger.LogInformation("Created the trades schema");
        }
        // Databases created before the trigram index existed get it here (no-ops otherwise).
        await ExecuteAsync(connection, "CREATE EXTENSION IF NOT EXISTS pg_trgm", cancellationToken);
        await ExecuteAsync(connection, $"CREATE INDEX IF NOT EXISTS {TradesDatabase.TraderNameTrigramIndex} ON traders USING gin (name gin_trgm_ops)", cancellationToken);
        if (await db.Trades.AnyAsync(cancellationToken)) return;

        var count = configuration.GetValue("Seed:TradeCount", 100_000);
        var sw = Stopwatch.StartNew();
        var data = TradeGenerator.Generate(count);

        await CopyAsync(connection, "COPY traders (id, name) FROM STDIN (FORMAT BINARY)", data.Traders, async (w, t, ct) =>
        {
            await w.WriteAsync(t.Id, NpgsqlDbType.Integer, ct);
            await w.WriteAsync(t.Name, NpgsqlDbType.Text, ct);
        }, cancellationToken);
        await CopyAsync(connection, "COPY counterparties (id, name) FROM STDIN (FORMAT BINARY)", data.Counterparties, async (w, c, ct) =>
        {
            await w.WriteAsync(c.Id, NpgsqlDbType.Integer, ct);
            await w.WriteAsync(c.Name, NpgsqlDbType.Text, ct);
        }, cancellationToken);
        await CopyAsync(connection, "COPY instruments (id, ticker, name, currency) FROM STDIN (FORMAT BINARY)", data.Instruments, async (w, i, ct) =>
        {
            await w.WriteAsync(i.Id, NpgsqlDbType.Integer, ct);
            await w.WriteAsync(i.Ticker, NpgsqlDbType.Text, ct);
            await w.WriteAsync(i.Name, NpgsqlDbType.Text, ct);
            await w.WriteAsync(i.Currency, NpgsqlDbType.Text, ct);
        }, cancellationToken);
        await CopyAsync(connection,
            "COPY trades (id, trade_date, booked_at, trader_id, desk, region, counterparty_id, instrument_id, side, quantity, price, notional, status, is_settled, commission, notes) FROM STDIN (FORMAT BINARY)",
            data.Trades, async (w, t, ct) =>
            {
                await w.WriteAsync(t.Id, NpgsqlDbType.Integer, ct);
                await w.WriteAsync(t.TradeDate, NpgsqlDbType.Date, ct);
                await w.WriteAsync(t.BookedAt, NpgsqlDbType.Timestamp, ct);
                await w.WriteAsync(t.TraderId, NpgsqlDbType.Integer, ct);
                await w.WriteAsync(t.Desk, NpgsqlDbType.Text, ct);
                await w.WriteAsync(t.Region, NpgsqlDbType.Text, ct);
                await w.WriteAsync(t.CounterpartyId, NpgsqlDbType.Integer, ct);
                await w.WriteAsync(t.InstrumentId, NpgsqlDbType.Integer, ct);
                await w.WriteAsync((int)t.Side, NpgsqlDbType.Integer, ct);
                await w.WriteAsync(t.Quantity, NpgsqlDbType.Integer, ct);
                await w.WriteAsync(t.Price, NpgsqlDbType.Numeric, ct);
                await w.WriteAsync(t.Notional, NpgsqlDbType.Numeric, ct);
                await w.WriteAsync((int)t.Status, NpgsqlDbType.Integer, ct);
                await w.WriteAsync(t.IsSettled, NpgsqlDbType.Boolean, ct);
                if (t.Commission is { } commission) await w.WriteAsync(commission, NpgsqlDbType.Numeric, ct);
                else await w.WriteNullAsync(ct);
                if (t.Notes is { } notes) await w.WriteAsync(notes, NpgsqlDbType.Text, ct);
                else await w.WriteNullAsync(ct);
            }, cancellationToken);
        await ExecuteAsync(connection, "ANALYZE", cancellationToken);
        logger.LogInformation("Seeded {Traders} traders and {Count:N0} trades in {Elapsed} ms", data.Traders.Count, count, sw.ElapsedMilliseconds);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static async Task CopyAsync<TRow>(NpgsqlConnection connection, string copy, IEnumerable<TRow> rows,
        Func<NpgsqlBinaryImporter, TRow, CancellationToken, Task> write, CancellationToken cancellationToken)
    {
        await using var writer = await connection.BeginBinaryImportAsync(copy, cancellationToken);
        foreach (var row in rows)
        {
            await writer.StartRowAsync(cancellationToken);
            await write(writer, row, cancellationToken);
        }
        await writer.CompleteAsync(cancellationToken);
    }

    private static async Task<bool> TableExistsAsync(NpgsqlConnection connection, string table, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("SELECT to_regclass(@name) IS NOT NULL", connection);
        command.Parameters.AddWithValue("name", table);
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
