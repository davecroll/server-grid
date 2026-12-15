using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using ServerGridSample.Data;
using ServerGridSample.Grids;

namespace ServerGrid.Tests;

/// <summary>Runs only when <see cref="Variable"/> holds a Postgres connection string (the database is recreated).</summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public const string Variable = "SERVERGRID_TEST_POSTGRES";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(Variable))) Skip = $"Set {Variable} to a Postgres connection string to run.";
    }
}

/// <summary>The sample's EF Core grid and its schema, seeded with the test trades. Created only for Postgres runs.</summary>
public sealed class PostgresDatabase : IAsyncLifetime
{
    public NpgsqlDataSource? DataSource { get; private set; }

    public async Task InitializeAsync()
    {
        var connectionString = Environment.GetEnvironmentVariable(PostgresFactAttribute.Variable);
        if (string.IsNullOrEmpty(connectionString)) return;
        DataSource = NpgsqlDataSource.Create(connectionString);
        await using var db = new TradesDb(new DbContextOptionsBuilder<TradesDb>().UseNpgsql(DataSource).Options);
        await db.Database.EnsureDeletedAsync();
        await db.Database.EnsureCreatedAsync(); // includes pg_trgm and the trigram index on traders.name
        db.Traders.AddRange(TestGrids.Data.Traders.Select(t => new Trader { Id = t.Id, Name = t.Name }));
        db.Counterparties.AddRange(TestGrids.Data.Counterparties.Select(c => new Counterparty { Id = c.Id, Name = c.Name }));
        db.Instruments.AddRange(TestGrids.Data.Instruments.Select(i => new Instrument { Id = i.Id, Ticker = i.Ticker, Name = i.Name, Currency = i.Currency }));
        db.Trades.AddRange(TestGrids.Trades.Select(t => new Trade
        {
            Id = t.Id, TradeDate = t.TradeDate, BookedAt = t.BookedAt, TraderId = t.TraderId, Desk = t.Desk, Region = t.Region,
            CounterpartyId = t.CounterpartyId, InstrumentId = t.InstrumentId, Side = t.Side, Quantity = t.Quantity, Price = t.Price,
            Notional = t.Notional, Status = t.Status, IsSettled = t.IsSettled, Commission = t.Commission, Notes = t.Notes,
        }));
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (DataSource is not null) await DataSource.DisposeAsync();
    }

    /// <summary>The sample grids as the app registers them: "trades" (EF Core) and "trades-sql" (raw SQL).</summary>
    public IReadOnlyList<GridDefinition> Grids(bool cached)
    {
        var services = new ServiceCollection();
        services.AddSingleton(DataSource!);
        services.AddPooledDbContextFactory<TradesDb>(o => o.UseNpgsql(DataSource!));
        var ef = services.AddGrid<TradesGrid>();
        var sql = services.AddGrid<TradesSqlGrid>();
        if (cached) { ef.WithMemoryCache(); sql.WithMemoryCache(); }
        var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<IGridRegistry>();
        return [registry.Find("trades")!.WithServices(provider), registry.Find("trades-sql")!.WithServices(provider)];
    }

    /// <summary>The sample's trade queue and the workflow service that enriches it, registered as the app does.</summary>
    public (GridDefinition Grid, TradeWorkflow Workflow) TradeQueue()
    {
        var services = new ServiceCollection();
        services.AddPooledDbContextFactory<TradesDb>(o => o.UseNpgsql(DataSource!));
        services.AddSingleton(DataSource!);
        services.AddSingleton<TradeWorkflow>();
        services.AddGrid<TradeQueueGrid>();
        services.AddGrid<TradesGrid>();      // the workflow invalidates the trade grids after an action
        services.AddGrid<TradesSqlGrid>();
        var provider = services.BuildServiceProvider();
        return (provider.GetRequiredService<IGridRegistry>().Find("trade-queue")!.WithServices(provider), provider.GetRequiredService<TradeWorkflow>());
    }

    /// <summary>The sample's traders grid: an adapter over <see cref="TraderDirectory"/>.</summary>
    public GridDefinition TradersGrid()
    {
        var services = new ServiceCollection();
        services.AddSingleton(DataSource!);
        services.AddSingleton<TraderDirectory>();
        services.AddGrid<TradersGrid>();
        var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IGridRegistry>().Find("traders")!.WithServices(provider);
    }
}

public class PostgresTests(PostgresDatabase database) : IClassFixture<PostgresDatabase>
{
    private static readonly Trade[] Trades = TestGrids.Trades;

    [PostgresFact]
    public async Task The_trade_queue_gets_its_actions_from_the_workflow()
    {
        var (grid, workflow) = database.TradeQueue();
        var open = Trades.Where(t => TradeWorkflow.Open.Contains(t.Status)).ToList();
        var page = await grid.Rows(new GridQuery { EndRow = 200, Sort = [new GridSort("id")] });
        Assert.Equal(open.Count, page.RowCount);
        Assert.Equal(open.OrderBy(t => t.Id).Take(200).Select(t => t.Id), page.Ids());

        var work = Enumerable.Range(0, page.Rows!.Count).Select(i => (Trade: (Trade)page.Rows[i], Work: (TradeWorkItem)page.Extra(i, "workflow")!)).ToList();
        Assert.All(work.Where(w => w.Trade.Status == TradeStatus.Confirmed), w => Assert.Equal([TradeWorkflow.Settle], w.Work.Actions));
        Assert.All(work.Where(w => w.Trade.Status == TradeStatus.Failed), w => Assert.Equal("Settlement failed", w.Work.Hold));
        Assert.Contains(work, w => w.Work.Actions.Contains(TradeWorkflow.Escalate)); // over a desk limit: not in the database
        Assert.Contains(work, w => w.Work.Actions.Contains(TradeWorkflow.Confirm));

        // Escalating lives in the workflow only; releasing confirms the trade in the database.
        var (trade, _) = work.First(w => w.Work.Actions.Contains(TradeWorkflow.Escalate));
        Assert.False(await workflow.RunAsync(trade.Id, TradeWorkflow.Confirm, new(), default)); // not allowed in this state
        try
        {
            Assert.True(await workflow.RunAsync(trade.Id, TradeWorkflow.Escalate, new(), default));
            var held = await grid.Rows(new GridQuery { Filter = new ConditionFilter("id", FilterOperator.EqualTo, trade.Id) });
            Assert.Equal([TradeWorkflow.Release, TradeWorkflow.Cancel], ((TradeWorkItem)held.Extra(0, "workflow")!).Actions);
            Assert.True(await workflow.RunAsync(trade.Id, TradeWorkflow.Release, new(), default));
            var released = await grid.Rows(new GridQuery { Filter = new ConditionFilter("id", FilterOperator.EqualTo, trade.Id) });
            Assert.Equal(TradeStatus.Confirmed, ((Trade)released.Rows![0]).Status);
            Assert.Equal([TradeWorkflow.Settle], ((TradeWorkItem)released.Extra(0, "workflow")!).Actions);
        }
        finally
        {
            await using var db = new TradesDb(new DbContextOptionsBuilder<TradesDb>().UseNpgsql(database.DataSource!).Options);
            await db.Trades.Where(t => t.Id == trade.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, trade.Status));
        }
    }

    [PostgresFact]
    public async Task Filters_sorts_groups_and_value_lists_match_linq()
    {
        foreach (var grid in database.Grids(cached: false).Concat(database.Grids(cached: true)))
        {
            var name = $"{grid.Id} ({grid.DataSource.GetType().Name})";
            foreach (var (caseName, (query, expected)) in SourceConsistencyTests.LeafQueries.Where(c => c.Value.Query.QuickSearch is null))
            {
                var expectedIds = Trades.Where(expected).Select(t => t.Id).Order().ToArray();
                var actual = await SourceConsistencyTests.AllIds(grid, query);
                Assert.True(expectedIds.AsEnumerable().SequenceEqual(actual), $"{name}: {caseName}");
            }

            var page = await grid.Rows(new GridQuery
            {
                StartRow = 120, EndRow = 170, Filter = new ConditionFilter("region", FilterOperator.EqualTo, "EMEA"),
                Sort = [new GridSort("tradeDate", SortDirection.Desc), new GridSort("notional")],
            });
            Assert.Equal(Trades.Where(t => t.Region == "EMEA").OrderByDescending(t => t.TradeDate).ThenBy(t => t.Notional).ThenBy(t => t.Id)
                .Skip(120).Take(50).Select(t => t.Id), page.Ids());

            var groups = (await grid.Rows(new GridQuery
            {
                GroupBy = ["desk"],
                Aggregates = [new GridAggregate("notional", GridAggFunc.Sum), new GridAggregate("quantity", GridAggFunc.Avg), new GridAggregate("commission", GridAggFunc.Max)],
                Sort = [new GridSort("notional", SortDirection.Desc)],
            })).Groups!;
            var expectedGroups = Trades.GroupBy(t => t.Desk).OrderByDescending(g => g.Sum(t => t.Notional)).ToList();
            Assert.Equal(expectedGroups.Select(g => (object?)g.Key), groups.Select(g => g.Key));
            Assert.Equal(expectedGroups.Select(g => g.Sum(t => t.Notional)), groups.Select(g => (decimal)g.Aggregates["notional"]!));
            Assert.Equal(expectedGroups.Select(g => g.Max(t => t.Commission)), groups.Select(g => (decimal?)g.Aggregates["commission"]));
            for (var i = 0; i < groups.Count; i++)
                Assert.Equal(expectedGroups[i].Average(t => t.Quantity), Convert.ToDouble(groups[i].Aggregates["quantity"]), 6);

            var statuses = (await grid.Rows(new GridQuery { GroupBy = ["status"] })).Groups!;
            Assert.Equal(Trades.Select(t => t.Status).Distinct().Order().Cast<object?>(), statuses.Select(g => g.Key));

            var desks = await grid.GetValuesAsync(new GridValuesQuery { Column = "desk", Filter = new SetFilter("region", ["APAC"]) }, grid.Context());
            Assert.Equal(Trades.Where(t => t.Region == "APAC").Select(t => t.Desk).ToHashSet(), desks.Values.Cast<string>().ToHashSet());
            var notes = await grid.GetValuesAsync(new GridValuesQuery { Column = "notes", Search = "HEDGE" }, grid.Context());
            Assert.NotEmpty(notes.Values);
            Assert.All(notes.Values.Cast<string>(), v => Assert.Contains("hedge", v, StringComparison.OrdinalIgnoreCase));
        }
    }

    [PostgresFact]
    public async Task Quick_search_finds_misspelled_trader_names_best_first()
    {
        // A trader with a long last name, misspelled by dropping a letter: "Mia Johnson" -> "Mia Jonson".
        var trader = TestGrids.Data.Traders.Where(t => Trades.Any(x => x.TraderId == t.Id)).First(t => t.Name.Split(' ')[1].Length >= 6);
        var last = trader.Name.Split(' ')[1];
        var misspelled = trader.Name.Split(' ')[0] + " " + last.Remove(2, 1);
        Assert.DoesNotContain(Trades, t => t.Trader.Name.Contains(misspelled, StringComparison.OrdinalIgnoreCase));

        int[]? previous = null;
        foreach (var grid in database.Grids(cached: false).Concat(database.Grids(cached: true)))
        {
            var result = await grid.Rows(new GridQuery { QuickSearch = misspelled, EndRow = 200 });
            var rows = result.Rows!.Cast<Trade>().ToList();
            Assert.NotEmpty(rows);
            Assert.Equal(trader.Name, rows[0].Trader.Name); // the closest name ranks first
            Assert.True(result.RowCount >= Trades.Count(t => t.Trader.Name == trader.Name), grid.Id);

            // EF Core and raw SQL rank identically; cached grids search in Postgres too.
            var ids = result.Ids();
            if (previous is not null) Assert.Equal(previous, ids);
            previous = ids;

            var sorted = await grid.Rows(new GridQuery { QuickSearch = misspelled, EndRow = 50, Sort = [new GridSort("id")] });
            Assert.Equal(sorted.Ids().Order(), sorted.Ids());
        }
    }

    [PostgresFact]
    public async Task Raw_sql_rows_built_from_the_columns_match_ef_core()
    {
        var (ef, sql) = (database.Grids(cached: false)[0], database.Grids(cached: false)[1]);
        var query = new GridQuery { Sort = [new GridSort("id")], EndRow = 500 };
        var efRows = (await ef.Rows(query)).Rows!;
        var sqlRows = (await sql.Rows(query)).Rows!;

        Assert.Equal(efRows.Count, sqlRows.Count);
        foreach (var (expected, actual) in efRows.Zip(sqlRows))
            foreach (var column in sql.Schema.Columns)
                Assert.Equal(ef.RowAccessor.GetValue(expected, column.Key), sql.RowAccessor.GetValue(actual, column.Key));
    }

    [PostgresFact]
    public async Task Traders_adapter_translates_filters_sort_and_paging_into_service_criteria()
    {
        var grid = database.TradersGrid();
        var summaries = TestGrids.Data.Traders.Select(tr =>
        {
            var trades = Trades.Where(t => t.TraderId == tr.Id).ToList();
            return new { tr.Id, tr.Name, Trades = (long)trades.Count, Notional = trades.Sum(t => t.Notional) };
        }).ToList();
        var notionals = summaries.Select(s => s.Notional).Order().ToList();
        var (low, high) = (notionals[notionals.Count / 4], notionals[notionals.Count * 3 / 4]);

        var query = new GridQuery
        {
            Filter = GridFilter.All(
                new ConditionFilter("name", FilterOperator.Contains, "A"),
                new ConditionFilter("notional", FilterOperator.GreaterThanOrEqual, low),
                new ConditionFilter("notional", FilterOperator.LessThanOrEqual, high)),
            Sort = [new GridSort("trades", SortDirection.Desc)],
            EndRow = 1000,
        };
        var expected = summaries
            .Where(s => s.Name.Contains('a', StringComparison.OrdinalIgnoreCase) && s.Notional >= low && s.Notional <= high)
            .OrderByDescending(s => s.Trades).ThenBy(s => s.Id)
            .Select(s => s.Id).ToList();
        Assert.NotEmpty(expected);

        var all = await grid.Rows(query);
        Assert.Equal(expected, all.Rows!.Cast<TraderSummary>().Select(t => t.Id));
        Assert.Equal(expected.Count, all.RowCount);

        var page = await grid.Rows(query with { StartRow = 2, EndRow = 5 });
        Assert.Equal(expected.Skip(2).Take(3), page.Rows!.Cast<TraderSummary>().Select(t => t.Id));
        Assert.Equal(expected.Count, page.RowCount);

        var greaterThan = await Assert.ThrowsAsync<GridQueryException>(() => grid.Rows(new GridQuery
        {
            Filter = new ConditionFilter("notional", FilterOperator.GreaterThan, low),
        }));
        Assert.Equal("This grid cannot filter Notional with \"is greater than\".", greaterThan.Message);
        await Assert.ThrowsAsync<GridQueryException>(() => grid.Rows(new GridQuery { Sort = [new GridSort("trades"), new GridSort("name")] }));
    }
}
