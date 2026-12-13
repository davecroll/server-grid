using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ServerGrid.AspNetCore;
using ServerGrid.EntityFrameworkCore;
using ServerGridSample.Data;
using ServerGridSample.Grids;

namespace ServerGrid.Tests;

/// <summary>EF Core translation (SQLite in-memory): joins through navigations, LIKE, enum sets, date ranges, GroupBy, value lists, caching. Postgres: see PostgresTests.</summary>
public class EfCoreTests : IAsyncLifetime
{
    private const int Count = 2000;
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private ServiceProvider _services = null!;
    private GridDefinition _grid = null!;
    private GridDefinition _cached = null!;
    private static readonly List<Trade> Data = TestGrids.Trades.Take(Count).ToList();

    public async Task InitializeAsync()
    {
        await _connection.OpenAsync();
        var services = new ServiceCollection().AddDbContextFactory<TradesDb>(o => o.UseSqlite(_connection));
        services.AddGrid("ef", sp => TestGrids.Build("ef", g => g.FromDbContext<Trade, TradesDb>(db => db.Trades), sp));
        services.AddGrid("ef-cached", sp => TestGrids.Build("ef-cached", g => g.FromDbContext<Trade, TradesDb>(db => db.Trades), sp)).WithMemoryCache();
        _services = services.BuildServiceProvider();

        await using (var db = await _services.GetRequiredService<IDbContextFactory<TradesDb>>().CreateDbContextAsync())
        {
            await db.Database.EnsureCreatedAsync();
            // Detached copies, so EF tracking never touches the shared test data.
            db.Traders.AddRange(TestGrids.Data.Traders.Select(t => new Trader { Id = t.Id, Name = t.Name }));
            db.Counterparties.AddRange(TestGrids.Data.Counterparties.Select(c => new Counterparty { Id = c.Id, Name = c.Name }));
            db.Instruments.AddRange(TestGrids.Data.Instruments.Select(i => new Instrument { Id = i.Id, Ticker = i.Ticker, Name = i.Name, Currency = i.Currency }));
            db.Trades.AddRange(TestGrids.Detached.Take(Count).Select(t => new Trade
            {
                Id = t.Id, TradeDate = t.TradeDate, BookedAt = t.BookedAt, TraderId = t.TraderId, Desk = t.Desk, Region = t.Region,
                CounterpartyId = t.CounterpartyId, InstrumentId = t.InstrumentId, Side = t.Side, Quantity = t.Quantity, Price = t.Price,
                Notional = t.Notional, Status = t.Status, IsSettled = t.IsSettled, Commission = t.Commission, Notes = t.Notes,
            }));
            await db.SaveChangesAsync();
        }
        var registry = _services.GetRequiredService<IGridRegistry>();
        _grid = registry.Find("ef")!;
        _cached = registry.Find("ef-cached")!;
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private Task<GridRowsResult> Rows(GridDefinition grid, GridQuery q) => grid.GetRowsAsync(q, grid.Context(_services)).AsTask();

    [Fact]
    public async Task Filters_on_navigation_columns_translate_to_sql_and_rows_carry_their_entities()
    {
        var result = await Rows(_grid, new GridQuery
        {
            EndRow = 1000,
            Filter = GridFilter.All(
                new ConditionFilter("trader", FilterOperator.Contains, "SMI"),
                new SetFilter("status", ["Settled", "New"]),
                new ConditionFilter("bookedAt", FilterOperator.Between, "2022-01-01", "2023-06-30"),
                new ConditionFilter("currency", FilterOperator.EqualTo, "usd")),
            Sort = [new GridSort("tradeDate", SortDirection.Desc)],
        });
        var expected = Data.Where(t => t.Trader.Name.Contains("smi", StringComparison.OrdinalIgnoreCase)
                                       && t.Status is TradeStatus.Settled or TradeStatus.New
                                       && t.BookedAt >= new DateTime(2022, 1, 1) && t.BookedAt < new DateTime(2023, 7, 1)
                                       && t.Instrument.Currency == "USD")
            .OrderByDescending(t => t.TradeDate).ThenBy(t => t.Id).ToList();
        Assert.Equal(expected.Count, result.RowCount);
        Assert.Equal(expected.Select(t => t.Id), result.Ids());
        // The projection loads the navigations the columns read through.
        Assert.Equal(expected.Select(t => t.Trader.Name), result.Rows!.Select(r => _grid.RowAccessor.GetValue(r, "trader")));
        Assert.Equal(expected.Select(t => (object)t.Trader.Id), result.Rows!.Select(r => _grid.RowAccessor.GetValue(r, "traderId")));
    }

    [Fact]
    public async Task Group_by_navigation_with_aggregates_translates()
    {
        var groups = (await Rows(_grid, new GridQuery
        {
            GroupBy = ["counterparty"],
            Aggregates = [new GridAggregate("quantity", GridAggFunc.Sum), new GridAggregate("quantity", GridAggFunc.Avg)],
            EndRow = 1000,
        })).Groups!;
        var expected = Data.GroupBy(t => t.Counterparty.Name).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        Assert.Equal(expected.Select(g => (object?)g.Key), groups.Select(g => g.Key));
        Assert.Equal(expected.Select(g => (long)g.Sum(t => t.Quantity)), groups.Select(g => Convert.ToInt64(g.Aggregates["quantity"])));
        Assert.Equal(expected.Select(g => (long)g.Count()), groups.Select(g => g.ChildCount));
    }

    [Fact]
    public async Task Value_lists_translate()
    {
        var values = await _grid.GetValuesAsync(new GridValuesQuery { Column = "desk", Search = "eq" }, _grid.Context(_services));
        Assert.Equal(["Equities"], values.Values.Cast<string>());
        var tickers = await _grid.GetValuesAsync(new GridValuesQuery { Column = "ticker" }, _grid.Context(_services));
        Assert.Equal(Data.Select(t => t.Instrument.Ticker).Distinct().Count(), tickers.Values.Count);
        var notes = await _grid.GetValuesAsync(new GridValuesQuery { Column = "notes" }, _grid.Context(_services));
        Assert.True(notes.HasBlanks);
    }

    [Fact]
    public async Task Cached_ef_grid_loads_once_with_one_object_per_related_entity()
    {
        Assert.IsType<InMemoryGridDataSource<Trade>>(_cached.DataSource);
        var block = await Rows(_cached, new GridQuery { EndRow = 50, Sort = [new GridSort("id")] });
        var expected = Data.OrderBy(t => t.Id).Take(50).ToList();
        Assert.Equal(Count, block.RowCount);
        Assert.Equal(expected.Select(t => t.Notes), block.Rows!.Cast<Trade>().Select(t => t.Notes));
        Assert.Equal(expected.Select(t => t.Trader.Name), block.Rows!.Cast<Trade>().Select(t => t.Trader.Name));

        // FromDbContext loads with identity resolution: trades of one trader share one Trader object.
        var all = new List<Trade>();
        for (var start = 0; start < Count; start += 1000)
            all.AddRange((await Rows(_cached, new GridQuery { StartRow = start, EndRow = start + 1000, Sort = [new GridSort("id")] })).Rows!.Cast<Trade>());
        Assert.Equal(all.Select(t => t.Trader.Id).Distinct().Count(), all.Select(t => t.Trader).Distinct(ReferenceEqualityComparer.Instance).Count());

        var groups = (await Rows(_cached, new GridQuery { GroupBy = ["trader"], EndRow = 1000 })).Groups!;
        Assert.Equal(Data.Select(t => t.Trader.Name).Distinct().Count(), groups.Count);
    }
}

public class EndpointTests
{
    [Fact]
    public async Task Http_endpoints_serve_schema_rows_values_and_errors()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddGrid("trades", _ => TestGrids.Build("trades", b => b.FromItems(TestGrids.Trades).Limits(new GridLimits { MaxBlockSize = 250 })));
        await using var app = builder.Build();
        app.MapServerGrids("/api/grids");
        await app.StartAsync();
        var http = app.GetTestClient();

        var list = await http.GetFromJsonAsync<JsonArray>("/api/grids");
        Assert.Equal("trades", list![0]!["id"]!.GetValue<string>());

        var schema = await http.GetFromJsonAsync<JsonObject>("/api/grids/trades/schema");
        Assert.Equal("id", schema!["rowKey"]!.GetValue<string>());
        Assert.Equal(250, schema["limits"]!["maxBlockSize"]!.GetValue<int>()); // front ends size their blocks from this
        var columns = schema["columns"]!.AsArray();
        var side = columns.First(c => c!["key"]!.GetValue<string>() == "side")!;
        Assert.Equal("enum", side["dataType"]!.GetValue<string>());
        Assert.Equal(["Buy", "Sell"], side["enumValues"]!.AsArray().Select(v => v!.GetValue<string>()));
        Assert.Null(side["clrType"]);
        var trader = columns.First(c => c!["key"]!.GetValue<string>() == "trader")!;
        Assert.Equal("/traders/{traderId}", trader["link"]!.GetValue<string>());
        Assert.True(trader["searchable"]!.GetValue<bool>()); // text columns are searched by the default quick search
        Assert.True(columns.First(c => c!["key"]!.GetValue<string>() == "traderId")!["auxiliary"]!.GetValue<bool>());

        var rows = await (await http.PostAsJsonAsync("/api/grids/trades/rows", JsonNode.Parse("""
            {"startRow":0,"endRow":2,"filter":{"type":"condition","column":"desk","operator":"equalTo","value":"FX"},"sort":[{"column":"id","direction":"asc"}]}
            """))).Content.ReadFromJsonAsync<JsonObject>();
        var first = rows!["rows"]![0]!.AsObject();
        Assert.Equal(columns.Count, first.Count);       // exactly the schema columns, auxiliary ones included
        Assert.Equal("FX", first["desk"]!.GetValue<string>());
        var expectedFirst = TestGrids.Trades.Where(t => t.Desk == "FX").OrderBy(t => t.Id).First();
        Assert.Equal(expectedFirst.Trader.Name, first["trader"]!.GetValue<string>());
        Assert.Equal(expectedFirst.Trader.Id, first["traderId"]!.GetValue<int>());
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}$", first["tradeDate"]!.GetValue<string>());
        Assert.Equal(TestGrids.Trades.Count(t => t.Desk == "FX"), rows["rowCount"]!.GetValue<long>());

        var groups = await (await http.PostAsJsonAsync("/api/grids/trades/rows", JsonNode.Parse("""
            {"groupBy":["region"],"aggregates":[{"column":"notional","func":"sum"}]}
            """))).Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal(3, groups!["rowCount"]!.GetValue<long>());
        Assert.NotNull(groups["groups"]![0]!["aggregates"]!["notional"]);

        var values = await (await http.PostAsJsonAsync("/api/grids/trades/values", JsonNode.Parse("""{"column":"region"}"""))).Content.ReadFromJsonAsync<JsonObject>();
        Assert.Equal(["Americas", "APAC", "EMEA"], values!["values"]!.AsArray().Select(v => v!.GetValue<string>()));

        var bad = await http.PostAsJsonAsync("/api/grids/trades/rows", JsonNode.Parse("""{"sort":[{"column":"secret"}]}"""));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("Unknown column", await bad.Content.ReadAsStringAsync());

        // Malformed bodies are the client's fault: 400 (or 415), never a 500.
        foreach (var body in new[] { """{"sort":null}""", """{"filter":{"type":"and"}}""", """{"filter":{"type":"or","filters":null}}""", "{\"endRow\":" })
        {
            var malformed = await http.PostAsync("/api/grids/trades/rows", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
            Assert.True(malformed.StatusCode == HttpStatusCode.BadRequest, $"{body}: {(int)malformed.StatusCode}");
        }
        var notJson = await http.PostAsync("/api/grids/trades/rows", new StringContent("startRow=0", System.Text.Encoding.UTF8, "application/x-www-form-urlencoded"));
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, notJson.StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/api/grids/nope/schema")).StatusCode);
    }
}
