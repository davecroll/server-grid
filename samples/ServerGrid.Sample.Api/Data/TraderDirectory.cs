using System.Text;
using Npgsql;

namespace ServerGridSample.Data;

/// <summary>One trader with activity totals, for the trader pages and the traders grid.</summary>
public sealed record TraderSummary(
    int Id, string Name, long Trades, long Counterparties, decimal Notional, decimal? Commission, DateOnly? FirstTrade, DateOnly? LastTrade);

/// <summary>What <see cref="TraderDirectory.SearchAsync"/> can sort by.</summary>
public enum TraderSort { Name, Trades, Counterparties, Notional, Commission, FirstTrade, LastTrade }

/// <summary>
/// The criteria <see cref="TraderDirectory.SearchAsync"/> understands, the shape a repository method or a REST API
/// typically takes: one optional value per field, one sort, a page.
/// </summary>
public sealed class TraderSearch
{
    /// <summary>Free text, matched against names.</summary>
    public string? Text { get; set; }
    public string? NameContains { get; set; }
    public long? MinTrades { get; set; }
    public long? MaxTrades { get; set; }
    public decimal? MinNotional { get; set; }
    public decimal? MaxNotional { get; set; }
    public DateOnly? LastTradeFrom { get; set; }
    public DateOnly? LastTradeTo { get; set; }
    public TraderSort SortBy { get; set; }
    public bool Descending { get; set; }
    public int Skip { get; set; }
    public int Take { get; set; } = 100;
}

/// <summary>A page of traders and the number matching the criteria (null when the page is past the end).</summary>
public sealed record TraderSearchResult(IReadOnlyList<TraderSummary> Traders, long? Total);

/// <summary>
/// Looks traders up in Postgres (raw SQL). Used by the trader pages, the /api/traders endpoint and, through
/// <c>TraderDirectoryAdapter</c>, the traders grid.
/// </summary>
public sealed class TraderDirectory(NpgsqlDataSource database)
{
    private const string Summaries = """
        SELECT tr.id, tr.name, count(t.id) AS trades, count(DISTINCT t.counterparty_id) AS counterparties,
               coalesce(sum(t.notional), 0) AS notional, sum(t.commission) AS commission,
               min(t.trade_date) AS first_trade, max(t.trade_date) AS last_trade
        FROM traders tr
        LEFT JOIN trades t ON t.trader_id = tr.id
        GROUP BY tr.id, tr.name
        """;

    public async Task<TraderSummary?> FindAsync(int id, CancellationToken cancellationToken = default)
    {
        await using var command = database.CreateCommand($"SELECT * FROM ({Summaries}) s WHERE s.id = @id");
        command.Parameters.AddWithValue("id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Read(reader) : null;
    }

    /// <summary>One page of traders matching <paramref name="search"/>, with the total.</summary>
    public async Task<TraderSearchResult> SearchAsync(TraderSearch search, CancellationToken cancellationToken = default)
    {
        await using var command = database.CreateCommand();
        var where = new List<string>();
        void Add(string condition, object value)
        {
            where.Add(condition.Replace("@p", "@p" + command.Parameters.Count));
            command.Parameters.AddWithValue("p" + command.Parameters.Count, value);
        }

        if (search.Text is { } text) Add("s.name ILIKE @p", "%" + EscapeLike(text) + "%");
        if (search.NameContains is { } name) Add("s.name ILIKE @p", "%" + EscapeLike(name) + "%");
        if (search.MinTrades is { } minTrades) Add("s.trades >= @p", minTrades);
        if (search.MaxTrades is { } maxTrades) Add("s.trades <= @p", maxTrades);
        if (search.MinNotional is { } minNotional) Add("s.notional >= @p", minNotional);
        if (search.MaxNotional is { } maxNotional) Add("s.notional <= @p", maxNotional);
        if (search.LastTradeFrom is { } from) Add("s.last_trade >= @p", from);
        if (search.LastTradeTo is { } to) Add("s.last_trade <= @p", to);

        var orderBy = search.SortBy switch
        {
            TraderSort.Trades => "s.trades",
            TraderSort.Counterparties => "s.counterparties",
            TraderSort.Notional => "s.notional",
            TraderSort.Commission => "s.commission",
            TraderSort.FirstTrade => "s.first_trade",
            TraderSort.LastTrade => "s.last_trade",
            _ => "s.name",
        };
        var sql = new StringBuilder($"SELECT s.*, count(*) OVER () AS total FROM ({Summaries}) s");
        if (where.Count > 0) sql.Append(" WHERE ").AppendJoin(" AND ", where);
        sql.Append($" ORDER BY {orderBy} {(search.Descending ? "DESC" : "ASC")} NULLS LAST, s.id");
        sql.Append($" LIMIT {search.Take} OFFSET {search.Skip}");
        command.CommandText = sql.ToString();

        var traders = new List<TraderSummary>();
        long? total = search.Skip == 0 ? 0 : null;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            traders.Add(Read(reader));
            total = reader.GetInt64(reader.GetOrdinal("total"));
        }
        return new TraderSearchResult(traders, total);
    }

    private static TraderSummary Read(NpgsqlDataReader r) => new(
        r.GetInt32(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetDecimal(4),
        r.IsDBNull(5) ? null : r.GetDecimal(5),
        r.IsDBNull(6) ? null : r.GetFieldValue<DateOnly>(6),
        r.IsDBNull(7) ? null : r.GetFieldValue<DateOnly>(7));

    private static string EscapeLike(string text) => text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
