using Npgsql;

namespace ServerGridSample.Data;

/// <summary>One trader with activity totals, for the trader pages.</summary>
public sealed record TraderSummary(
    int Id, string Name, long Trades, long Counterparties, decimal Notional, decimal? Commission, DateOnly? FirstTrade, DateOnly? LastTrade);

/// <summary>Looks traders up in Postgres (raw SQL). Used by the Blazor trader page and the /api/traders endpoint.</summary>
public sealed class TraderDirectory(NpgsqlDataSource database)
{
    public async Task<TraderSummary?> FindAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var command = database.CreateCommand("""
            SELECT tr.id, tr.name, count(t.id), count(DISTINCT t.counterparty_id),
                   coalesce(sum(t.notional), 0), sum(t.commission), min(t.trade_date), max(t.trade_date)
            FROM traders tr
            LEFT JOIN trades t ON t.trader_id = tr.id
            WHERE tr.id = @id
            GROUP BY tr.id, tr.name
            """);
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;
        return new TraderSummary(
            reader.GetInt32(0), reader.GetString(1), reader.GetInt64(2), reader.GetInt64(3), reader.GetDecimal(4),
            reader.IsDBNull(5) ? null : reader.GetDecimal(5),
            reader.IsDBNull(6) ? null : reader.GetFieldValue<DateOnly>(6),
            reader.IsDBNull(7) ? null : reader.GetFieldValue<DateOnly>(7));
    }
}
