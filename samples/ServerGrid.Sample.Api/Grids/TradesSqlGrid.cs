using Npgsql;
using ServerGrid;
using ServerGrid.Sql;
using ServerGridSample.Data;

namespace ServerGridSample.Grids;

/// <summary>
/// The same trades grid as <see cref="TradesGrid"/>, over raw SQL through ADO.NET (Npgsql) instead of EF Core. The
/// query returns one column per grid column, named by its key; ServerGrid.Sql adds filtering, sorting, paging,
/// grouping and value lists around it, and fills each <see cref="Trade"/> from the columns' selectors (the
/// "trader" column sets <c>Trade.Trader.Name</c>). Quick search is the same trigram match on trader names, written as SQL.
/// </summary>
public sealed class TradesSqlGrid(NpgsqlDataSource database) : GridConfiguration<Trade>
{
    /// <summary>The trades query: one column per grid column, named by key ("traderId" is the trader link's id).</summary>
    public const string Query = """
        SELECT t.id, t.trade_date AS "tradeDate", t.booked_at AS "bookedAt",
               tr.id AS "traderId", tr.name AS trader, t.desk, t.region,
               cp.name AS counterparty, i.ticker, i.name AS instrument, i.currency,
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
        .FromSql(database, Query, options => options.QuickSearch(
            match: "{trader} % @search OR {trader} %> @search",
            rank: "GREATEST(similarity({trader}, @search), word_similarity(@search, {trader}))"));
}
