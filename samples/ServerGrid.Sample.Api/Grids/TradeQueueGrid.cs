using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ServerGrid;
using ServerGrid.EntityFrameworkCore;
using ServerGridSample.Data;

namespace ServerGridSample.Grids;

/// <summary>
/// Open trades waiting for someone to act on them. The rows come from Postgres; what can be done with each one comes
/// from <see cref="TradeWorkflow"/>, a service the query knows nothing about, asked about each page of rows at once
/// (<c>Enrich</c>). The pages render the actions as buttons and run them through the workflow.
/// </summary>
public sealed class TradeQueueGrid : GridConfiguration<Trade>
{
    public override string Id => "trade-queue";

    protected override void Configure(GridBuilder<Trade> grid) => grid
        .Title("Trade queue")
        .RowKey(t => t.Id)
        .Column(t => t.Id, c => c.Header("Trade #").Width(90).Format("D"))
        .Column(t => t.TradeDate, c => c.Width(110))
        .Column("trader", t => t.Trader.Name, c => c.Width(150).LinkTo(t => t.Trader.Id, "/traders/{id}"))
        .Column(t => t.Desk, c => c.Width(120).Groupable())
        .Column("ticker", t => t.Instrument.Ticker, c => c.Width(90))
        .Column(t => t.Side, c => c.Width(80))
        .Column(t => t.Quantity, c => c.Width(110).Format("N0"))
        .Column(t => t.Notional, c => c.Width(150).Format("N2").Aggregations(GridAggFunc.Sum))
        .Column(t => t.Status, c => c.Width(110).Groupable())
        .FromDbContext((TradesDb db) => db.Trades.Where(t => TradeWorkflow.Open.Contains(t.Status)),
            options => options.UseLike((s, p, e) => EF.Functions.ILike(s, p, e)))
        // Per page, in one call: the workflow's view of each trade (its actions and why it is held). Not cached, so it
        // is always current; not a column, so it cannot be sorted or filtered. The pages read it as data.workflow
        // (React) or Extra<TradeWorkItem>(row, "workflow") (Blazor). The service comes from the request's services,
        // so it may be scoped, and it may itself depend on the grids (it invalidates them).
        .Enrich("workflow", async (trades, context, ct) =>
        {
            var work = await context.Services.GetRequiredService<TradeWorkflow>().GetWorkAsync(trades, context.User, ct);
            return trades.Select(t => work[t.Id]);
        });
}
