using ServerGrid;
using ServerGridSample.Data;

namespace ServerGridSample.Grids;

/// <summary>
/// Traders with their activity totals, served by <see cref="TraderDirectoryAdapter"/> from an existing service
/// method rather than a query the grid can compose. Columns the service cannot filter are marked
/// <c>Filterable(false)</c>, so the front ends offer no filter for them.
/// </summary>
public sealed class TradersGrid : GridConfiguration<TraderSummary>
{
    public override string Id => "traders";

    protected override void Configure(GridBuilder<TraderSummary> grid) => grid
        .Title("Traders (adapter)")
        .RowKey(t => t.Id)
        .Column(t => t.Id, c => c.Hidden().Sortable(false).Filterable(false))
        .Column(t => t.Name, c => c.Header("Trader").Width(180).LinkTo(t => t.Id, "/traders/{id}"))
        .Column(t => t.Trades, c => c.Width(110).Format("N0"))
        .Column(t => t.Counterparties, c => c.Width(140).Format("N0").Filterable(false))
        .Column(t => t.Notional, c => c.Width(170).Format("N2"))
        .Column(t => t.Commission, c => c.Width(140).Format("N2").Filterable(false))
        .Column(t => t.FirstTrade, c => c.Width(120).Filterable(false))
        .Column(t => t.LastTrade, c => c.Width(120))
        .FromAdapter<TraderDirectoryAdapter>();
}

/// <summary>
/// Translates grid requests into <see cref="TraderSearch"/> criteria for <see cref="TraderDirectory.SearchAsync"/>,
/// the way an adapter for a REST API or a stored procedure would. The service supports one condition per field
/// (a name fragment, ranges on numbers and dates) and one sort; anything else is refused with a message the user sees.
/// </summary>
public sealed class TraderDirectoryAdapter(TraderDirectory directory) : GridAdapter<TraderSummary>
{
    // Rows and quick search only: no grouping or value lists, which the service cannot provide.
    public override GridCapabilities Capabilities => GridCapabilities.RowsOnly with { QuickSearch = true };

    protected override async ValueTask<GridPage<TraderSummary>> GetRowsAsync(GridRowsRequest request, GridContext context, CancellationToken cancellationToken)
    {
        var search = new TraderSearch { Text = request.QuickSearch, Skip = request.Skip, Take = request.Take };

        // The filter arrives as a tree; this service takes one value per field, so list the terms and map each one.
        // Values already have the column's type (long for trades, decimal for notional, DateOnly for dates).
        foreach (var term in GridFilter.AndTerms(request.Filter))
        {
            switch (term)
            {
                case ConditionFilter { Column: "name", Operator: FilterOperator.Contains, Value: string text }:
                    search.NameContains = text;
                    break;
                case ConditionFilter { Column: "trades" } c:
                    (search.MinTrades, search.MaxTrades) = Range(c, search.MinTrades, search.MaxTrades);
                    break;
                case ConditionFilter { Column: "notional" } c:
                    (search.MinNotional, search.MaxNotional) = Range(c, search.MinNotional, search.MaxNotional);
                    break;
                case ConditionFilter { Column: "lastTrade" } c:
                    (search.LastTradeFrom, search.LastTradeTo) = Range(c, search.LastTradeFrom, search.LastTradeTo);
                    break;
                default:
                    throw Unsupported(term);
            }
        }

        if (request.Sort.Count > 1) throw new NotSupportedException("Traders can be sorted by one column at a time.");
        if (request.Sort is [var sort])
        {
            search.SortBy = sort.Column switch
            {
                "name" => TraderSort.Name,
                "trades" => TraderSort.Trades,
                "counterparties" => TraderSort.Counterparties,
                "notional" => TraderSort.Notional,
                "commission" => TraderSort.Commission,
                "firstTrade" => TraderSort.FirstTrade,
                "lastTrade" => TraderSort.LastTrade,
                _ => throw new NotSupportedException($"Traders cannot be sorted by {sort.Column}."),
            };
            search.Descending = sort.Descending;
        }

        var result = await directory.SearchAsync(search, cancellationToken);
        return new GridPage<TraderSummary>(result.Traders, result.Total);
    }

    /// <summary>
    /// Narrows a (min, max) range by one condition. Every condition must hold, so of two bounds on the same side the
    /// tighter one wins: "at least 10" and "at least 5" is "at least 10".
    /// </summary>
    private (TValue? Min, TValue? Max) Range<TValue>(ConditionFilter c, TValue? min, TValue? max) where TValue : struct, IComparable<TValue>
    {
        var (low, high) = c.Operator switch
        {
            FilterOperator.EqualTo => ((TValue?)c.Value, (TValue?)c.Value),
            FilterOperator.GreaterThanOrEqual => ((TValue?)c.Value, null),
            FilterOperator.LessThanOrEqual => (null, (TValue?)c.Value),
            FilterOperator.Between => ((TValue?)c.Value, (TValue?)c.Value2),
            _ => throw Unsupported(c),
        };
        return (Pick(min, low, higher: true), Pick(max, high, higher: false));

        static TValue? Pick(TValue? a, TValue? b, bool higher) =>
            a is not { } x ? b : b is not { } y ? a : (x.CompareTo(y) >= 0) == higher ? x : y;
    }
}
