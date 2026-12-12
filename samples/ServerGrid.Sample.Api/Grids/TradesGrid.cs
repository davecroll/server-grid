using Microsoft.EntityFrameworkCore;
using ServerGrid;
using ServerGrid.EntityFrameworkCore;
using ServerGrid.Linq;
using ServerGridSample.Data;

namespace ServerGridSample.Grids;

/// <summary>
/// Trades from Postgres through EF Core: every operation becomes SQL, joined to traders, counterparties and
/// instruments through the navigations. Quick search also matches trader names fuzzily (pg_trgm similarity) and, with
/// no sort, returns the closest names first. The search ORs across joined columns, so it scans every trade.
/// <see cref="TradesSqlGrid"/> is the same grid written in raw SQL.
/// </summary>
public sealed class TradesGrid : GridConfiguration<Trade>
{
    public override string Id => "trades";

    protected override void Configure(GridBuilder<Trade> grid) => grid
        .Title("Trades (EF Core)")
        .AddTradeColumns()
        .QuickSearch(
            term => t => EF.Functions.TrigramsAreSimilar(t.Trader.Name, term) || EF.Functions.TrigramsAreWordSimilar(term, t.Trader.Name),
            term => t => Math.Max(EF.Functions.TrigramsSimilarity(t.Trader.Name, term), EF.Functions.TrigramsWordSimilarity(term, t.Trader.Name)))
        .FromDbContext<Trade, TradesDb>(db => db.Trades, options =>
            options.StringMatcher = new LikeStringMatcher((s, p, e) => EF.Functions.ILike(s, p, e), lowerCase: false));
}

public static class TradeColumns
{
    /// <summary>The trade grids' row key and columns (shared by both sample grids and the tests, which vary the source).</summary>
    public static GridBuilder<Trade> AddTradeColumns(this GridBuilder<Trade> grid) => grid
        .RowKey(t => t.Id)
        .Column(t => t.Id, c => c.Header("Trade #").Width(90).Pinned().Format("D"))
        .Column(t => t.TradeDate, c => c.Width(110).Groupable())
        .Column(t => t.BookedAt, c => c.Header("Booked").Width(150).Format("yyyy-MM-dd HH:mm"))
        .Column("trader", t => t.Trader.Name, c => c.Width(150).Groupable().LinkTo(t => t.Trader.Id, "/traders/{id}"))
        .Column(t => t.Desk, c => c.Width(120).Groupable())
        .Column(t => t.Region, c => c.Width(100).Groupable())
        .Column("counterparty", t => t.Counterparty.Name, c => c.Width(170).Groupable())
        .Column("ticker", t => t.Instrument.Ticker, c => c.Width(90).Groupable())
        .Column("instrument", t => t.Instrument.Name, c => c.Width(180))
        .Column(t => t.Side, c => c.Width(80).Groupable())
        .Column(t => t.Quantity, c => c.Width(110).Format("N0").Aggregations(GridAggFunc.Sum, GridAggFunc.Avg, GridAggFunc.Min, GridAggFunc.Max))
        .Column(t => t.Price, c => c.Width(110).Format("N2").Aggregations(GridAggFunc.Avg, GridAggFunc.Min, GridAggFunc.Max))
        .Column(t => t.Notional, c => c.Width(150).Format("N2").Aggregations(GridAggFunc.Sum, GridAggFunc.Avg, GridAggFunc.Min, GridAggFunc.Max))
        .Column("currency", t => t.Instrument.Currency, c => c.Header("Ccy").Width(70).Groupable())
        .Column(t => t.Status, c => c.Width(110).Groupable())
        .Column(t => t.IsSettled, c => c.Header("Settled").Width(90).Groupable())
        .Column(t => t.Commission, c => c.Width(120).Format("N2").Aggregations(GridAggFunc.Sum, GridAggFunc.Avg, GridAggFunc.Min, GridAggFunc.Max))
        // Free text: filterable, but left out of quick search so searches stay on the short, indexed columns.
        .Column(t => t.Notes, c => c.Width(160).QuickSearch(false));
}
