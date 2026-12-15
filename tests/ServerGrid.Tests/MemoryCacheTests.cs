using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using ServerGrid.Sql;
using ServerGridSample.Data;
using ServerGridSample.Grids;

namespace ServerGrid.Tests;

public class MemoryCacheTests
{
    [Fact]
    public async Task Loads_once_then_filters_sorts_groups_and_lists_values_in_memory()
    {
        var calls = new List<GridQuery>();
        var grid = TestGrids.Cached(calls.Add);

        var block = await grid.Rows(new GridQuery { EndRow = 40, Filter = new SetFilter("desk", ["FX"]), Sort = [new GridSort("notional", SortDirection.Desc)] });
        var expected = TestGrids.Trades.Where(t => t.Desk == "FX").OrderByDescending(t => t.Notional).ThenBy(t => t.Id).Take(40).ToList();
        Assert.Equal(expected.Select(t => t.Id), block.Ids());
        Assert.Equal(expected.Select(t => t.Notes), block.Rows!.Cast<Trade>().Select(t => t.Notes));

        await grid.Rows(new GridQuery { GroupBy = ["trader"], Aggregates = [new GridAggregate("notional", GridAggFunc.Sum)] });
        await grid.GetValuesAsync(new GridValuesQuery { Column = "desk" }, grid.Context());

        var load = Assert.Single(calls); // one query for everything: the load
        Assert.Equal(int.MaxValue, load.EndRow);
        Assert.Null(load.Filter);
    }

    [Fact]
    public async Task Quick_search_goes_to_the_source()
    {
        var calls = new List<GridQuery>();
        var grid = TestGrids.Cached(calls.Add);
        await grid.Rows(new GridQuery { EndRow = 1 }); // load
        calls.Clear();

        var result = await grid.Rows(new GridQuery { QuickSearch = "goldman", Filter = new SetFilter("region", ["EMEA"]) });
        var search = Assert.Single(calls);
        Assert.Equal("goldman", search.QuickSearch);
        Assert.Equal(TestGrids.Trades.Count(t => t.Region == "EMEA" && t.Counterparty.Name.Contains("goldman", StringComparison.OrdinalIgnoreCase)), result.RowCount);
    }

    [Fact]
    public async Task Loaded_rows_share_equal_strings()
    {
        // TestGrids.Detached has a new string per row for every text value, as a database returns them.
        var rows = (await TestGrids.Cached().Rows(new GridQuery { EndRow = 1000, Sort = [new GridSort("id")] })).Rows!.Cast<Trade>().ToList();
        foreach (var sameDesk in rows.GroupBy(t => t.Desk))
            Assert.All(sameDesk, t => Assert.Same(sameDesk.First().Desk, t.Desk));
        foreach (var sameTrader in rows.GroupBy(t => t.Trader.Name))
            Assert.All(sameTrader, t => Assert.Same(sameTrader.First().Trader.Name, t.Trader.Name)); // through the navigation
        Assert.NotSame(TestGrids.Detached[0].Desk, TestGrids.Detached[1].Desk);
    }

    [Fact]
    public void Caching_is_chosen_at_registration()
    {
        var uncached = TestGrids.Registered("u", cached: false, g => g.FromQueryable(_ => TestGrids.Trades.AsQueryable()));
        Assert.IsType<QueryableGridDataSource<Trade>>(uncached.DataSource);
        Assert.IsType<InMemoryGridDataSource<Trade>>(TestGrids.Cached().DataSource);

        var sqlServices = new ServiceCollection();
        sqlServices.AddGrid("sql", _ => TestGrids.Sql()).WithMemoryCache();
        Assert.IsType<InMemoryGridDataSource<Trade>>(sqlServices.BuildServiceProvider().GetRequiredService<IGridRegistry>().Find("sql")!.DataSource);

        // Already in memory: caching again is a mistake, reported when the grid is built.
        var error = Assert.Throws<InvalidOperationException>(() => TestGrids.Registered("m", cached: true, g => g.FromItems(TestGrids.Trades)));
        Assert.Contains("cannot be cached", error.Message);
    }

    [Fact]
    public void Links_add_an_auxiliary_id_column()
    {
        var schema = TestGrids.InMemory().Schema;
        Assert.Equal("/traders/{traderId}", schema.GetColumn("trader").Link);
        var traderId = schema.GetColumn("traderId");
        Assert.True(traderId.Auxiliary);
        Assert.True(traderId is { Hidden: true, Sortable: false, Filterable: false, Groupable: false, Searchable: false });
        Assert.Throws<GridQueryException>(() => GridQueryNormalizer.Normalize(new GridQuery { Sort = [new GridSort("traderId")] }, schema, GridLimits.Default));
    }

    [Fact]
    public void A_link_template_must_use_its_value()
    {
        // Without {id} the value would travel with every row and never be used.
        var error = Assert.Throws<ArgumentException>(() =>
            new GridBuilder<Trade>("t").Column("trader", t => t.Trader.Name, c => c.LinkTo(t => t.Trader.Id, "/traders")));
        Assert.Contains("has no {id}", error.Message);
    }
}

/// <summary>
/// A grid's own quick search (QueryableGridOptions/InMemoryGridOptions/SqlGridOptions.QuickSearch): it replaces the
/// default "contains", and ranks matches when the user has not sorted.
/// </summary>
public class CustomQuickSearchTests
{
    // Stand-in for a fuzzy match: the term as an exact quantity, ranked by notional (quantity is not text, so the
    // default "contains" would never find it).
    public static TheoryData<string> Grids => ["memory", "queryable", "sql"];

    private static GridDefinition Grid(string kind) => kind switch
    {
        "memory" => TestGrids.Build("m", g => g.FromItems(TestGrids.Trades, o => o.QuickSearch(
            (t, term) => t.Quantity.ToString() == term, (t, term) => (double)t.Notional))),
        "queryable" => TestGrids.Build("q", g => g.FromQueryable(_ => TestGrids.Trades.AsQueryable(), o => o.QuickSearch(
            (t, term) => t.Quantity.ToString() == term, (t, term) => (double)t.Notional))),
        _ => TestGrids.Sql(o => o.QuickSearch("CAST({quantity} AS TEXT) = @search", "{notional}")),
    };

    [Theory, MemberData(nameof(Grids))]
    public async Task Replaces_the_default_and_ranks_when_the_user_has_not_sorted(string kind)
    {
        var grid = Grid(kind);
        var quantity = TestGrids.Trades.GroupBy(t => t.Quantity).OrderByDescending(g => g.Count()).First().Key;
        var term = quantity.ToString();
        var matches = TestGrids.Trades.Where(t => t.Quantity == quantity).ToList();
        Assert.True(matches.Count > 1);

        var ranked = await grid.Rows(new GridQuery { QuickSearch = $"  {term} ", EndRow = 1000 });
        Assert.Equal(matches.Count, ranked.RowCount);
        Assert.Equal(matches.OrderByDescending(t => t.Notional).ThenBy(t => t.Id).Select(t => t.Id), ranked.Ids());

        var sorted = await grid.Rows(new GridQuery { QuickSearch = term, EndRow = 1000, Sort = [new GridSort("id")] });
        Assert.Equal(matches.OrderBy(t => t.Id).Select(t => t.Id), sorted.Ids());

        // Text the default would find ("FX" is a desk) is not a match any more.
        Assert.Equal(0, (await grid.Rows(new GridQuery { QuickSearch = "FX" })).RowCount);
    }

    [Theory, MemberData(nameof(Grids))]
    public void The_schema_says_search_is_on_and_no_column_is_searched_by_contains(string kind)
    {
        var schema = Grid(kind).Schema;
        Assert.True(schema.Capabilities.QuickSearch);
        Assert.All(schema.Columns, c => Assert.False(c.Searchable));
    }

    [Fact]
    public void Without_a_search_or_a_searchable_column_there_is_no_search_box()
    {
        var grid = TestGrids.Build("n", g => g.FromItems(TestGrids.Trades));
        Assert.True(grid.Schema.Capabilities.QuickSearch); // text columns are searchable by default

        var numbers = new GridBuilder<Trade>("numbers").RowKey(t => t.Id).Column(t => t.Id).Column(t => t.Notional).FromItems(TestGrids.Trades).Build(TestGrids.Services);
        Assert.False(numbers.Schema.Capabilities.QuickSearch);
    }

    [Fact]
    public void Sql_search_placeholders_must_be_columns()
    {
        var unknown = Assert.Throws<InvalidOperationException>(() => TestGrids.Sql(o => o.QuickSearch("{nope} = @search")));
        Assert.Contains("{nope}", unknown.Message);
    }
}

public class SqlSourceTests
{
    [Fact]
    public async Task Values_are_parameters_never_sql_text()
    {
        var grid = TestGrids.Sql();
        var hostile = "x'); DROP TABLE trades; --";
        var result = await grid.Rows(new GridQuery
        {
            QuickSearch = hostile,
            Filter = GridFilter.Any(new ConditionFilter("desk", FilterOperator.Contains, "50%_\\"), new SetFilter("region", [hostile])),
        });
        Assert.Equal(0, result.RowCount);
        Assert.Equal(TestGrids.Trades.Length, (await grid.Rows(new GridQuery())).RowCount); // table still there
    }

    [Fact]
    public async Task Loader_grids_run_in_memory_over_raw_sql()
    {
        // FromLoader: one raw query, then every operation in memory.
        var loads = 0;
        var grid = TestGrids.Build("loader", g => g.FromLoader(async (context, ct) =>
        {
            loads++;
            await using var connection = await SqliteTrades.OpenAsync(context, ct);
            await using var command = connection.CreateCommand();
            command.CommandText = TradesSqlGrid.Query;
            await using var reader = await command.ExecuteReaderAsync(ct);
            var rows = new List<Trade>();
            while (await reader.ReadAsync(ct))
                rows.Add(new Trade
                {
                    Id = reader.GetInt32(reader.GetOrdinal("id")),
                    Desk = reader.GetString(reader.GetOrdinal("desk")),
                    Region = reader.GetString(reader.GetOrdinal("region")),
                    Trader = new Trader { Name = reader.GetString(reader.GetOrdinal("trader")) },
                });
            return rows;
        }));

        var fx = await grid.Rows(new GridQuery { Filter = new SetFilter("desk", ["FX"]), Sort = [new GridSort("id")], EndRow = 10 });
        var groups = await grid.Rows(new GridQuery { GroupBy = ["region"] });
        Assert.Equal(TestGrids.Trades.Where(t => t.Desk == "FX").Select(t => t.Id).Order().Take(10), fx.Ids());
        Assert.Equal(3, groups.RowCount);
        Assert.Equal(1, loads);
    }
}
