using ServerGridSample.Data;

namespace ServerGrid.Tests;

/// <summary>
/// Every source (in-memory, IQueryable, a memory cache over IQueryable, and raw SQL over SQLite) must give identical
/// answers to the same query; the expected values are computed independently with plain LINQ over the test data.
/// </summary>
public class SourceConsistencyTests
{
    private static readonly GridDefinition[] Sources = [TestGrids.InMemory(), TestGrids.Queryable(), TestGrids.Cached(), TestGrids.Sql()];
    private static readonly Trade[] Trades = TestGrids.Trades;

    public static TheoryData<string> LeafCases => new(LeafQueries.Keys);

    internal static readonly Dictionary<string, (GridQuery Query, Func<Trade, bool> Expected)> LeafQueries = new()
    {
        ["no filter"] = (new GridQuery(), _ => true),
        ["text contains (case-insensitive)"] = (Q(new ConditionFilter("trader", FilterOperator.Contains, "SMITH")),
            t => t.Trader.Name.Contains("smith", StringComparison.OrdinalIgnoreCase)),
        ["text not contains keeps nulls"] = (Q(new ConditionFilter("notes", FilterOperator.NotContains, "trade")),
            t => t.Notes is null || !t.Notes.Contains("trade", StringComparison.OrdinalIgnoreCase)),
        ["number between inclusive"] = (Q(new ConditionFilter("quantity", FilterOperator.Between, "500", "1500")),
            t => t.Quantity is >= 500 and <= 1500),
        ["number with exponent"] = (Q(new ConditionFilter("notional", FilterOperator.GreaterThan, "1e5")),
            t => t.Notional > 100_000m),
        ["date equals"] = (Q(new ConditionFilter("tradeDate", FilterOperator.EqualTo, "2022-06-01")),
            t => t.TradeDate == new DateOnly(2022, 6, 1)),
        ["timestamp equals a whole day"] = (Q(new ConditionFilter("bookedAt", FilterOperator.EqualTo, "2022-06-01")),
            t => DateOnly.FromDateTime(t.BookedAt) == new DateOnly(2022, 6, 1)),
        ["timestamp between whole days"] = (Q(new ConditionFilter("bookedAt", FilterOperator.Between, "2022-06-01", "2022-06-03")),
            t => DateOnly.FromDateTime(t.BookedAt) is var d && d >= new DateOnly(2022, 6, 1) && d <= new DateOnly(2022, 6, 3)),
        ["timestamp before a day"] = (Q(new ConditionFilter("bookedAt", FilterOperator.LessThan, "2022-02-01")),
            t => t.BookedAt < new DateTime(2022, 2, 1)),
        ["enum set"] = (Q(new SetFilter("status", ["Settled", "Failed"])),
            t => t.Status is TradeStatus.Settled or TradeStatus.Failed),
        ["enum ordering"] = (Q(new ConditionFilter("status", FilterOperator.NotEqualTo, "New")), t => t.Status != TradeStatus.New),
        ["set with blanks"] = (Q(new SetFilter("notes", [null, "Hedge"])), t => t.Notes is null or "Hedge"),
        ["exclude set"] = (Q(new SetFilter("desk", ["FX", "Rates"], Exclude: true)), t => t.Desk is not ("FX" or "Rates")),
        ["exclude set keeps nulls"] = (Q(new SetFilter("commission", [null], Exclude: true)), t => t.Commission is not null),
        ["boolean set from strings"] = (Q(new SetFilter("isSettled", ["true"])), t => t.IsSettled),
        ["is empty"] = (Q(new ConditionFilter("commission", FilterOperator.IsEmpty)), t => t.Commission is null),
        ["or of and"] = (Q(new OrFilter([
                new AndFilter([new ConditionFilter("desk", FilterOperator.EqualTo, "fx"), new ConditionFilter("side", FilterOperator.EqualTo, "Buy")]),
                new ConditionFilter("region", FilterOperator.StartsWith, "AP")])),
            t => (t.Desk == "FX" && t.Side == TradeSide.Buy) || t.Region.StartsWith("AP")),
        ["quick search"] = (new GridQuery { QuickSearch = "goldman" }, t => QuickMatch(t, "goldman")),
    };

    [Theory, MemberData(nameof(LeafCases))]
    public async Task Leaf_rows_match_expected_for_every_source(string name)
    {
        var (query, expected) = LeafQueries[name];
        var expectedIds = Trades.Where(expected).Select(t => t.Id).Order().ToArray();
        Assert.NotEmpty(expectedIds);

        foreach (var grid in Sources)
        {
            var result = await grid.Rows(query with { StartRow = 0, EndRow = 1000, Sort = [new GridSort("id")] });
            var all = await AllIds(grid, query);
            Assert.True(expectedIds.Length == result.RowCount, $"{grid.Id}/{name}: count {result.RowCount}, expected {expectedIds.Length}");
            Assert.Equal(expectedIds, all);
        }
    }

    [Fact]
    public async Task Multi_level_sort_and_paging_agree()
    {
        var query = new GridQuery
        {
            StartRow = 120, EndRow = 170,
            Sort = [new GridSort("tradeDate", SortDirection.Desc), new GridSort("notional")],
            Filter = new ConditionFilter("region", FilterOperator.EqualTo, "EMEA"),
        };
        var expected = Trades.Where(t => t.Region == "EMEA").OrderByDescending(t => t.TradeDate).ThenBy(t => t.Notional).ThenBy(t => t.Id)
            .Skip(120).Take(50).Select(t => t.Id).ToArray();
        foreach (var grid in Sources) Assert.Equal(expected, (await grid.Rows(query)).Ids());
    }

    [Fact]
    public async Task Group_levels_with_aggregates_agree()
    {
        var level0 = new GridQuery
        {
            GroupBy = ["region", "desk"],
            Aggregates = [new GridAggregate("notional", GridAggFunc.Sum), new GridAggregate("quantity", GridAggFunc.Avg), new GridAggregate("commission", GridAggFunc.Max)],
            Sort = [new GridSort("notional", SortDirection.Desc)],
            Filter = new ConditionFilter("side", FilterOperator.EqualTo, "Sell"),
        };
        var sells = Trades.Where(t => t.Side == TradeSide.Sell).ToList();
        var expected0 = sells.GroupBy(t => t.Region).OrderByDescending(g => g.Sum(t => t.Notional)).ToList();

        var level1 = level0 with { GroupKeys = ["EMEA"], Sort = [new GridSort("desk")] };
        var expected1 = sells.Where(t => t.Region == "EMEA").GroupBy(t => t.Desk).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();

        var leaf = level0 with { GroupKeys = ["EMEA", "FX"], Sort = [], EndRow = 1000 };
        var expectedLeaf = sells.Where(t => t.Region == "EMEA" && t.Desk == "FX").Select(t => t.Id).ToArray();

        foreach (var grid in Sources)
        {
            var groups0 = (await grid.Rows(level0)).Groups!;
            Assert.Equal(expected0.Select(g => (object?)g.Key), groups0.Select(g => g.Key));
            Assert.Equal(expected0.Select(g => (long)g.Count()), groups0.Select(g => g.ChildCount));
            // SQLite has no decimal type (REAL sums), so allow a cent of rounding.
            for (var i = 0; i < expected0.Count; i++)
                Assert.InRange(Convert.ToDecimal(groups0[i].Aggregates["notional"]) - expected0[i].Sum(t => t.Notional), -0.01m, 0.01m);
            Assert.Equal(expected0.Select(g => g.Max(t => t.Commission)), groups0.Select(g => (decimal?)g.Aggregates["commission"]));
            for (var i = 0; i < expected0.Count; i++)
                Assert.Equal(expected0[i].Average(t => t.Quantity), Convert.ToDouble(groups0[i].Aggregates["quantity"]), 6);

            var groups1 = await grid.Rows(level1);
            Assert.Equal(expected1.Count, groups1.RowCount);
            Assert.Equal(expected1.Select(g => (object?)g.Key), groups1.Groups!.Select(g => g.Key));

            var leafRows = await grid.Rows(leaf);
            Assert.Equal(expectedLeaf, leafRows.Ids().Order().ToArray());
        }
    }

    [Fact]
    public async Task Blank_group_merges_null_and_empty()
    {
        foreach (var grid in Sources)
        {
            var groups = (await grid.Rows(new GridQuery { GroupBy = ["trader"], EndRow = 1000 })).Groups!;
            Assert.Equal(Trades.Select(t => t.Trader.Name).Distinct().Count(), groups.Count);
        }
        var notes = (await TestGrids.InMemory().Rows(new GridQuery { GroupBy = ["region"], GroupKeys = [null] })).Rows!;
        Assert.Empty(notes);
    }

    [Fact]
    public async Task Value_lists_ignore_own_filter_and_report_blanks()
    {
        var filter = GridFilter.All(new SetFilter("desk", ["FX"]), new ConditionFilter("region", FilterOperator.EqualTo, "EMEA"));
        var expected = Trades.Where(t => t.Region == "EMEA").Select(t => t.Desk).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToArray();

        foreach (var grid in Sources)
        {
            var values = await grid.GetValuesAsync(new GridValuesQuery { Column = "desk", Filter = filter }, grid.Context());
            Assert.Equal(expected, values.Values.Cast<string>());
            Assert.False(values.HasBlanks);

            var notes = await grid.GetValuesAsync(new GridValuesQuery { Column = "notes", Limit = 3 }, grid.Context());
            Assert.True(notes.HasBlanks, grid.Id);
            Assert.True(notes.Truncated, grid.Id);
            Assert.Equal(3, notes.Values.Count);

            var searched = await grid.GetValuesAsync(new GridValuesQuery { Column = "counterparty", Search = "bank" }, grid.Context());
            Assert.All(searched.Values.Cast<string>(), v => Assert.Contains("bank", v, StringComparison.OrdinalIgnoreCase));
            Assert.NotEmpty(searched.Values);
        }
    }

    private static GridQuery Q(GridFilter filter) => new() { Filter = filter };

    private static bool QuickMatch(Trade t, string term) =>
        // Notes are not in quick search (sample columns).
        new[] { t.Trader.Name, t.Desk, t.Region, t.Counterparty.Name, t.Instrument.Ticker, t.Instrument.Name, t.Instrument.Currency }
            .Any(v => v?.Contains(term, StringComparison.OrdinalIgnoreCase) == true);

    internal static async Task<int[]> AllIds(GridDefinition grid, GridQuery query)
    {
        var ids = new List<int>();
        for (var start = 0; ; start += 1000)
        {
            var block = await grid.Rows(query with { StartRow = start, EndRow = start + 1000, Sort = [new GridSort("id")] });
            ids.AddRange(block.Ids());
            if (block.Rows!.Count < 1000) return [.. ids];
        }
    }
}
