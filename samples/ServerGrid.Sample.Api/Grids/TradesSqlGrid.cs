using System.Data;
using System.Data.Common;
using Npgsql;
using ServerGrid.Linq;
using ServerGrid.Sql;
using ServerGridSample.Data;

namespace ServerGridSample.Grids;

/// <summary>
/// The same trades grid as <see cref="TradesGrid"/>, over raw SQL through ADO.NET (Npgsql) instead of EF Core. The
/// query returns one column per grid column, named by its key; ServerGrid.Sql adds filtering, sorting, paging,
/// grouping and value lists around it, and <see cref="Read"/> maps each row. Quick search adds the same trigram
/// match on trader names, written as SQL.
/// </summary>
public sealed class TradesSqlGrid(NpgsqlDataSource database) : GridConfiguration<Trade>
{
    /// <summary>The trades query: one column per grid column, named by key (plus the ids the mapper needs).</summary>
    public const string Query = """
        SELECT t.id, t.trade_date AS "tradeDate", t.booked_at AS "bookedAt",
               tr.id AS "traderId", tr.name AS trader, t.desk, t.region,
               cp.id AS "counterpartyId", cp.name AS counterparty,
               i.id AS "instrumentId", i.ticker, i.name AS instrument, i.currency,
               t.side, t.quantity, t.price, t.notional, t.status, t.is_settled AS "isSettled", t.commission, t.notes
        FROM trades t
        JOIN traders tr ON tr.id = t.trader_id
        JOIN counterparties cp ON cp.id = t.counterparty_id
        JOIN instruments i ON i.id = t.instrument_id
        """;

    public override string Id => "trades-sql";

    protected override void Configure(GridBuilder<Trade> grid) => grid
        .Title("Trades (raw SQL)")
        .AddTradeColumns()
        .FromSql(database, Query, Read, options => options.QuickSearch(
            match: "{trader} % @search OR {trader} %> @search",
            rank: "GREATEST(similarity({trader}, @search), word_similarity(@search, {trader}))"));

    /// <summary>Maps one row of <see cref="Query"/> to a trade.</summary>
    public static Trade Read(DbDataReader r) => new()
    {
        Id = r.GetInt32("id"),
        TradeDate = r.GetFieldValue<DateOnly>("tradeDate"),
        BookedAt = r.GetDateTime("bookedAt"),
        TraderId = r.GetInt32("traderId"),
        Trader = new Trader { Id = r.GetInt32("traderId"), Name = r.GetString("trader") },
        Desk = r.GetString("desk"),
        Region = r.GetString("region"),
        CounterpartyId = r.GetInt32("counterpartyId"),
        Counterparty = new Counterparty { Id = r.GetInt32("counterpartyId"), Name = r.GetString("counterparty") },
        InstrumentId = r.GetInt32("instrumentId"),
        Instrument = new Instrument
        {
            Id = r.GetInt32("instrumentId"), Ticker = r.GetString("ticker"), Name = r.GetString("instrument"), Currency = r.GetString("currency"),
        },
        Side = (TradeSide)r.GetInt32("side"),
        Quantity = r.GetInt32("quantity"),
        Price = r.GetDecimal("price"),
        Notional = r.GetDecimal("notional"),
        Status = (TradeStatus)r.GetInt32("status"),
        IsSettled = r.GetBoolean("isSettled"),
        Commission = r.IsDBNull("commission") ? null : r.GetDecimal("commission"),
        Notes = r.IsDBNull("notes") ? null : r.GetString("notes"),
    };
}
