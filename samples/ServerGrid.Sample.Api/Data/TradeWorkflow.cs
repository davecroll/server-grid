using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ServerGrid;

namespace ServerGridSample.Data;

/// <summary>What a trade in the queue may need, and why it is held, as decided by <see cref="TradeWorkflow"/>.</summary>
public sealed record TradeWorkItem(string[] Actions, string? Hold);

/// <summary>
/// The trade workflow, standing in for a workflow engine or rules service: which actions each open trade allows
/// depends on its status, on desk risk limits kept here, and on escalations recorded here, none of which the trade
/// query knows. The trade queue grid asks it about a whole page at once (<c>Enrich</c>); the pages run actions
/// through <see cref="RunAsync"/>.
/// </summary>
public sealed class TradeWorkflow(IDbContextFactory<TradesDb> databases, IGridRegistry grids)
{
    public const string Confirm = "Confirm", Cancel = "Cancel", Escalate = "Escalate", Release = "Release", Settle = "Settle", Retry = "Retry";

    /// <summary>The statuses that put a trade in the queue.</summary>
    public static readonly TradeStatus[] Open = [TradeStatus.New, TradeStatus.Pending, TradeStatus.Confirmed, TradeStatus.Failed];

    // Risk limits per desk, in trade currency: a larger trade needs a risk manager's sign-off before it is confirmed.
    private static readonly Dictionary<string, decimal> Limits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["EM"] = 500_000m,
        ["Structured"] = 750_000m,
        ["Convertibles"] = 1_000_000m,
    };
    private const decimal DefaultLimit = 2_000_000m;

    // Trades waiting for a risk manager. Workflow state the database does not hold (it is lost on restart).
    private readonly ConcurrentDictionary<int, byte> _escalated = new();

    /// <summary>
    /// The actions and hold reason of each trade, in one call, as a remote workflow service would answer. A real one
    /// would also check <paramref name="user"/> (only a risk manager may release a trade); the sample has no sign-in.
    /// </summary>
    public Task<IReadOnlyDictionary<int, TradeWorkItem>> GetWorkAsync(IReadOnlyList<Trade> trades, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<int, TradeWorkItem> work = trades.ToDictionary(t => t.Id, Evaluate);
        return Task.FromResult(work);
    }

    /// <summary>Runs <paramref name="action"/> on a trade if the workflow allows it now; false when it does not.</summary>
    public async Task<bool> RunAsync(int tradeId, string action, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        await using var db = await databases.CreateDbContextAsync(cancellationToken);
        var trade = await db.Trades.FirstOrDefaultAsync(t => t.Id == tradeId, cancellationToken);
        if (trade is null || !Evaluate(trade).Actions.Contains(action)) return false;

        switch (action)
        {
            case Confirm: trade.Status = TradeStatus.Confirmed; break;
            case Cancel: trade.Status = TradeStatus.Cancelled; _escalated.TryRemove(tradeId, out _); break;
            case Settle: trade.Status = TradeStatus.Settled; trade.IsSettled = true; break;
            case Retry: trade.Status = TradeStatus.Pending; break;
            case Escalate: _escalated.TryAdd(tradeId, 0); break;
            case Release: _escalated.TryRemove(tradeId, out _); trade.Status = TradeStatus.Confirmed; break;
        }
        await db.SaveChangesAsync(cancellationToken);

        // The trade grids show this trade too: drop their cached rows, counts and groups.
        foreach (var grid in new[] { "trade-queue", "trades", "trades-sql" }) grids.Invalidate(grid);
        return true;
    }

    private TradeWorkItem Evaluate(Trade trade)
    {
        if (_escalated.ContainsKey(trade.Id))
            return new([Release, Cancel], "Waiting for risk sign-off");

        var limit = Limits.GetValueOrDefault(trade.Desk, DefaultLimit);
        var overLimit = trade.Notional > limit;
        return trade.Status switch
        {
            TradeStatus.New or TradeStatus.Pending when overLimit => new([Escalate, Cancel], $"Over the {trade.Desk} limit of {limit:N0}"),
            TradeStatus.New or TradeStatus.Pending => new([Confirm, Cancel], null),
            TradeStatus.Confirmed => new([Settle], null),
            TradeStatus.Failed => new([Retry, Cancel], "Settlement failed"),
            _ => new([], null),
        };
    }
}
