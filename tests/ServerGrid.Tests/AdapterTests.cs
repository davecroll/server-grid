using Microsoft.Extensions.DependencyInjection;
using ServerGridSample.Data;

namespace ServerGrid.Tests;

/// <summary>
/// A stand-in for an external API: it understands AND-ed set filters and equality conditions only (enough for the
/// group path and simple filters), sorts by one column, and searches trader names. Requests are recorded.
/// </summary>
internal class TradeApiAdapter : GridAdapter<Trade>
{
    public List<GridRowsRequest> RowRequests { get; } = [];
    public bool ReportTotal { get; init; } = true;
    public Func<long?>? Count { get; init; }
    public bool LoadAll { get; init; }

    public override GridCapabilities Capabilities => GridCapabilities.RowsOnly with { QuickSearch = true };
    public override bool CanLoadAll => LoadAll;

    protected override ValueTask<GridPage<Trade>> GetRowsAsync(GridRowsRequest request, GridContext context, CancellationToken cancellationToken)
    {
        lock (RowRequests) RowRequests.Add(request);
        var rows = Matching(request.Filter, request.QuickSearch);
        if (request.Sort is [var sort, ..])
        {
            var get = Columns[sort.Column].Getter;
            rows = sort.Descending ? rows.OrderByDescending(get).ThenBy(t => t.Id) : rows.OrderBy(get).ThenBy(t => t.Id);
        }
        var all = rows.ToList();
        var page = all.Skip(request.Skip).Take(request.Take).ToList();
        return ValueTask.FromResult(new GridPage<Trade>(page, ReportTotal ? all.Count : null));
    }

    protected override ValueTask<long?> CountAsync(GridRowsRequest request, GridContext context, CancellationToken cancellationToken) =>
        ValueTask.FromResult(Count?.Invoke());

    protected IEnumerable<Trade> Matching(GridFilter? filter, string? quickSearch)
    {
        var terms = GridFilter.AndTerms(filter);
        return TestGrids.Trades
            .Where(t => terms.All(term => Matches(t, term)))
            .Where(t => quickSearch is null || t.Trader.Name.Contains(quickSearch, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => t.Id)
            .ToList();
    }

    private bool Matches(Trade t, GridFilter term) => term switch
    {
        SetFilter set => set.Values.Contains(Columns[set.Column].Getter(t)) != set.Exclude,
        ConditionFilter { Operator: FilterOperator.EqualTo } c => Equals(Columns[c.Column].Getter(t), c.Value),
        _ => throw Unsupported(term),
    };
}

/// <summary>The same API, with grouping (sum of notional) and value lists.</summary>
internal sealed class GroupingTradeApiAdapter : TradeApiAdapter
{
    public List<GridGroupsRequest> GroupRequests { get; } = [];
    public List<GridValuesRequest> ValueRequests { get; } = [];

    public override GridCapabilities Capabilities => GridCapabilities.All;

    protected override ValueTask<IReadOnlyList<GridGroupRow>> GetGroupsAsync(GridGroupsRequest request, GridContext context, CancellationToken cancellationToken)
    {
        GroupRequests.Add(request);
        var key = Columns[request.Column].Getter;
        IReadOnlyList<GridGroupRow> groups = Matching(request.Filter, request.QuickSearch).GroupBy(key)
            .Select(g => new GridGroupRow(g.Key, g.Count(), request.Aggregates.ToDictionary(a => a.Column, a => (object?)g.Sum(t => t.Notional))))
            .ToList();
        return ValueTask.FromResult(groups);
    }

    protected override ValueTask<GridValuesResult> GetValuesAsync(GridValuesRequest request, GridContext context, CancellationToken cancellationToken)
    {
        ValueRequests.Add(request);
        var values = Matching(request.Filter, request.QuickSearch).Select(Columns[request.Column].Getter).OfType<string>().Distinct().Order().ToList();
        return ValueTask.FromResult(new GridValuesResult(values.Take(request.Limit).ToList<object>(), false, values.Count > request.Limit));
    }
}

public class AdapterTests
{
    private static GridDefinition Grid(GridAdapter<Trade> adapter) => TestGrids.Build("api", g => g.FromAdapter(adapter));

    [Fact]
    public async Task Rows_arrive_as_a_flat_request()
    {
        var api = new TradeApiAdapter();
        var grid = Grid(api);

        var result = await grid.Rows(new GridQuery
        {
            StartRow = 20, EndRow = 30, QuickSearch = "son",
            Filter = new SetFilter("desk", ["FX", "Rates"]), Sort = [new GridSort("notional", SortDirection.Desc)],
        });

        var request = Assert.Single(api.RowRequests);
        Assert.Equal((20, 10, "son"), (request.Skip, request.Take, request.QuickSearch));
        Assert.Equal(new GridSort("notional", SortDirection.Desc), Assert.Single(request.Sort));
        Assert.Equal(new SetFilter("desk", ["FX", "Rates"]).ToKey(), request.Filter!.ToKey());

        var expected = TestGrids.Trades.Where(t => t.Desk is "FX" or "Rates" && t.Trader.Name.Contains("son", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.Equal(expected.Count, result.RowCount);
        Assert.Equal(expected.OrderByDescending(t => t.Notional).ThenBy(t => t.Id).Skip(20).Take(10).Select(t => t.Id), result.Ids());
    }

    [Fact]
    public async Task Totals_come_from_the_page_the_count_or_a_short_block()
    {
        var reported = await Grid(new TradeApiAdapter()).Rows(new GridQuery { EndRow = 10 });
        Assert.Equal(TestGrids.Trades.Length, reported.RowCount);

        var counted = await Grid(new TradeApiAdapter { ReportTotal = false, Count = () => 1234 }).Rows(new GridQuery { EndRow = 10 });
        Assert.Equal(1234, counted.RowCount);

        var unknown = await Grid(new TradeApiAdapter { ReportTotal = false }).Rows(new GridQuery { EndRow = 10 });
        Assert.Null(unknown.RowCount);

        var lastBlock = await Grid(new TradeApiAdapter { ReportTotal = false }).Rows(new GridQuery { StartRow = TestGrids.Trades.Length - 3, EndRow = TestGrids.Trades.Length + 7 });
        Assert.Equal(TestGrids.Trades.Length, lastBlock.RowCount); // 3 rows of 10: the end, no count needed
    }

    [Fact]
    public async Task Only_declared_operations_are_offered()
    {
        var grid = Grid(new TradeApiAdapter());
        Assert.Equal(GridCapabilities.RowsOnly with { QuickSearch = true }, grid.Schema.Capabilities);
        Assert.All(grid.Schema.Columns, c => Assert.False(c.Groupable));
        Assert.All(grid.Schema.Columns, c => Assert.Empty(c.AggFuncs));

        // Rejected before the adapter runs.
        await Assert.ThrowsAsync<GridQueryException>(() => grid.Rows(new GridQuery { GroupBy = ["desk"] }));
        await Assert.ThrowsAsync<GridQueryException>(async () => await grid.GetValuesAsync(new GridValuesQuery { Column = "desk" }, grid.Context()));
        var noSearch = TestGrids.Build("rows", g => g.FromPages((_, _, _) => ValueTask.FromResult(new GridPage<Trade>([]))));
        await Assert.ThrowsAsync<GridQueryException>(() => noSearch.Rows(new GridQuery { QuickSearch = "x" }));
    }

    [Fact]
    public async Task Groups_are_sorted_and_paged_for_the_adapter_and_group_keys_become_filters()
    {
        var api = new GroupingTradeApiAdapter();
        var grid = Grid(api);
        var emea = TestGrids.Trades.Where(t => t.Region == "EMEA").ToList();

        var desks = await grid.Rows(new GridQuery
        {
            GroupBy = ["region", "desk"], GroupKeys = ["EMEA"], StartRow = 1, EndRow = 4,
            Aggregates = [new GridAggregate("notional", GridAggFunc.Sum)], Sort = [new GridSort("notional", SortDirection.Desc)],
        });
        var request = Assert.Single(api.GroupRequests);
        Assert.Equal("desk", request.Column);
        Assert.Equal(new SetFilter("region", ["EMEA"]).ToKey(), request.Filter!.ToKey());
        var expected = emea.GroupBy(t => t.Desk).OrderByDescending(g => g.Sum(t => t.Notional)).ToList();
        Assert.Equal(expected.Count, desks.RowCount);
        Assert.Equal(expected.Skip(1).Take(3).Select(g => (object?)g.Key), desks.Groups!.Select(g => g.Key));

        var leaves = await grid.Rows(new GridQuery { GroupBy = ["region", "desk"], GroupKeys = ["EMEA", "FX"], EndRow = 1000 });
        Assert.Equal(emea.Where(t => t.Desk == "FX").Select(t => t.Id), leaves.Ids());
        Assert.Equal(GridFilter.All(new SetFilter("region", ["EMEA"]), new SetFilter("desk", ["FX"]))!.ToKey(), api.RowRequests[^1].Filter!.ToKey());
    }

    [Fact]
    public async Task Value_lists_get_the_other_filters()
    {
        var api = new GroupingTradeApiAdapter();
        var grid = Grid(api);
        var result = await grid.GetValuesAsync(new GridValuesQuery
        {
            Column = "desk", Filter = GridFilter.All(new SetFilter("desk", ["FX"]), new SetFilter("region", ["APAC"])), Search = "e", Limit = 50,
        }, grid.Context());

        var request = Assert.Single(api.ValueRequests);
        Assert.Equal(("desk", "e", 50), (request.Column, request.Search, request.Limit));
        Assert.Equal(new SetFilter("region", ["APAC"]).ToKey(), request.Filter!.ToKey()); // its own filter removed
        Assert.Equal(TestGrids.Trades.Where(t => t.Region == "APAC").Select(t => t.Desk).Distinct().Order(), result.Values.Cast<string>());
    }

    [Fact]
    public async Task Filters_the_adapter_cannot_handle_are_bad_requests_not_server_errors()
    {
        // The fake API only understands AND-ed equality and set filters; what it cannot do becomes a 400.
        var grid = Grid(new TradeApiAdapter());
        var or = await Assert.ThrowsAsync<GridQueryException>(() => grid.Rows(new GridQuery
        {
            Filter = GridFilter.Any(new SetFilter("desk", ["FX"]), new ConditionFilter("notional", FilterOperator.EqualTo, 1000m)),
        }));
        Assert.Equal("This grid cannot combine filters with OR.", or.Message);

        var header = grid.Schema.Columns.Single(c => c.Key == "notional").Header ?? "notional";
        var greaterThan = await Assert.ThrowsAsync<GridQueryException>(() => grid.Rows(new GridQuery
        {
            Filter = GridFilter.All(new SetFilter("desk", ["FX"]), new ConditionFilter("notional", FilterOperator.GreaterThan, 1000m)),
        }));
        Assert.Equal($"This grid cannot filter {header} with \"is greater than\".", greaterThan.Message);
    }

    [Fact]
    public void And_terms_flatten_nested_ands()
    {
        var desk = new SetFilter("desk", ["FX"]);
        var region = new ConditionFilter("region", FilterOperator.EqualTo, "APAC");
        var side = new ConditionFilter("side", FilterOperator.EqualTo, "Buy");

        Assert.Empty(GridFilter.AndTerms(null));
        Assert.Equal([desk], GridFilter.AndTerms(desk));
        Assert.Equal([desk, region, side], GridFilter.AndTerms(new AndFilter([desk, new AndFilter([region, side])])));
        Assert.Throws<GridQueryException>(() => GridFilter.AndTerms(new AndFilter([desk, new OrFilter([region, side])])));
    }

    [Fact]
    public void Declarations_are_checked_when_the_grid_is_built()
    {
        Assert.Contains("GetGroupsAsync", Assert.Throws<InvalidOperationException>(() => Grid(new DeclaresTooMuch(GridCapabilities.RowsOnly with { Grouping = true }))).Message);
        Assert.Contains("GetValuesAsync", Assert.Throws<InvalidOperationException>(() => Grid(new DeclaresTooMuch(GridCapabilities.RowsOnly with { ValueLists = true }))).Message);
        Assert.Contains("without grouping", Assert.Throws<InvalidOperationException>(() => Grid(new DeclaresTooMuch(GridCapabilities.RowsOnly with { Aggregation = true }))).Message);

        var shared = new TradeApiAdapter();
        Grid(shared);
        Assert.Contains("one per grid", Assert.Throws<InvalidOperationException>(() => Grid(shared)).Message);
    }

    [Fact]
    public async Task Adapters_are_created_with_dependency_injection()
    {
        var services = new ServiceCollection().AddSingleton(new TradeApiOptions(Desk: "Credit")).BuildServiceProvider();
        var grid = TestGrids.Build("di", g => g.FromAdapter<CreditOnlyAdapter>(), services);
        var rows = await grid.Rows(new GridQuery { EndRow = 1000 });
        Assert.Equal(TestGrids.Trades.Count(t => t.Desk == "Credit"), rows.RowCount);
    }

    [Fact]
    public async Task Memory_cache_needs_an_adapter_that_can_load_everything()
    {
        var error = Assert.Throws<InvalidOperationException>(() => TestGrids.Registered("paged", cached: true, g => g.FromAdapter(new TradeApiAdapter())));
        Assert.Contains("cannot be cached", error.Message);
        Assert.Throws<InvalidOperationException>(() => TestGrids.Registered("custom", cached: true,
            g => g.FromSource((columns, _) => new TradeApiAdapter())));

        var api = new TradeApiAdapter { LoadAll = true };
        var cached = TestGrids.Registered("loadable", cached: true, g => g.FromAdapter(api));
        Assert.IsType<InMemoryGridDataSource<Trade>>(cached.DataSource);
        await cached.Rows(new GridQuery { Filter = new SetFilter("desk", ["FX"]), EndRow = 10 });
        var sorted = await cached.Rows(new GridQuery { Sort = [new GridSort("id", SortDirection.Desc)], EndRow = 10 });
        Assert.Equal(TestGrids.Trades.OrderByDescending(t => t.Id).Take(10).Select(t => t.Id), sorted.Ids());

        var load = Assert.Single(api.RowRequests); // one load; filtering and sorting ran in memory
        Assert.Equal((0, int.MaxValue), (load.Skip, load.Take));

        await cached.Rows(new GridQuery { QuickSearch = "son", EndRow = 10 }); // quick search still goes to the adapter
        Assert.Equal("son", api.RowRequests[^1].QuickSearch);
    }

    private sealed class DeclaresTooMuch(GridCapabilities capabilities) : GridAdapter<Trade>
    {
        public override GridCapabilities Capabilities => capabilities;
        protected override ValueTask<GridPage<Trade>> GetRowsAsync(GridRowsRequest request, GridContext context, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new GridPage<Trade>([]));
    }
}

public sealed record TradeApiOptions(string Desk);

internal sealed class CreditOnlyAdapter(TradeApiOptions options) : GridAdapter<Trade>
{
    protected override ValueTask<GridPage<Trade>> GetRowsAsync(GridRowsRequest request, GridContext context, CancellationToken cancellationToken)
    {
        var rows = TestGrids.Trades.Where(t => t.Desk == options.Desk).ToList();
        return ValueTask.FromResult(new GridPage<Trade>(rows.Skip(request.Skip).Take(request.Take).ToList(), rows.Count));
    }
}
