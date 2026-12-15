using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ServerGrid.AspNetCore;
using ServerGridSample.Data;

namespace ServerGrid.Tests;

/// <summary>Extras (<c>Enrich</c>): values computed for each page of leaf rows after the source has read them.</summary>
public class EnrichTests
{
    private static GridDefinition Enriched(List<int>? pageSizes = null, bool cached = false) =>
        TestGrids.Registered("enriched", cached, g => g
            .FromQueryable(_ => TestGrids.Trades.AsQueryable(), o => o.StringMatcher = OrdinalIgnoreCaseMatcher.Instance)
            .Enrich("label", (trades, _) => trades.Select(t => $"{t.Desk}-{t.Id}"))
            .Enrich("tags", async (trades, context, ct) =>
            {
                pageSizes?.Add(trades.Count);
                await Task.Yield();
                return trades.Select(t => t.Notional > 1_000_000 ? new[] { "big", context.User.Identity?.Name ?? "anon" } : []);
            }));

    [Fact]
    public async Task Extras_are_computed_once_per_page_in_row_order()
    {
        var pages = new List<int>();
        var grid = Enriched(pages);
        var result = await grid.Rows(new GridQuery { StartRow = 10, EndRow = 60, Sort = [new GridSort("notional", SortDirection.Desc)] });

        Assert.Equal(["label", "tags"], grid.Schema.Extras);
        Assert.Equal([50], pages); // one call for the page, not one per row
        var trades = result.Rows!.Cast<Trade>().ToList();
        for (var i = 0; i < trades.Count; i++)
        {
            Assert.Equal($"{trades[i].Desk}-{trades[i].Id}", result.Extra(i, "label"));
            Assert.Equal(trades[i].Notional > 1_000_000, ((string[])result.Extra(i, "tags")!).Length > 0);
        }
    }

    [Fact]
    public async Task Group_rows_and_empty_pages_are_not_enriched()
    {
        var pages = new List<int>();
        var grid = Enriched(pages);
        var groups = await grid.Rows(new GridQuery { GroupBy = ["desk"] });
        Assert.Null(groups.Extras);
        var none = await grid.Rows(new GridQuery { Filter = new ConditionFilter("desk", FilterOperator.EqualTo, "nope") });
        Assert.Null(none.Extras);
        Assert.Empty(pages);
    }

    [Fact]
    public async Task Extras_run_on_every_request_over_a_memory_cache_and_see_the_caller()
    {
        var pages = new List<int>();
        var grid = Enriched(pages, cached: true);
        var query = new GridQuery { EndRow = 20, Sort = [new GridSort("notional", SortDirection.Desc)] };
        var alice = grid.CreateContext(TestGrids.Services, new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "alice")], "test")));

        var first = await grid.GetRowsAsync(query, alice);
        var second = await grid.GetRowsAsync(query, grid.Context());

        Assert.Equal([20, 20], pages);
        Assert.Equal("alice", ((string[])first.Extra(0, "tags")!)[1]);
        Assert.Equal("anon", ((string[])second.Extra(0, "tags")!)[1]);
        Assert.Same(first.Rows![0], second.Rows![0]); // cached rows are shared; extras live beside them
    }

    [Fact]
    public async Task An_extra_must_return_one_value_per_row()
    {
        var grid = TestGrids.Build("short", g => g.FromItems(TestGrids.Trades).Enrich("x", (trades, _) => trades.Skip(1).Select(t => t.Id)));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => grid.Rows(new GridQuery { EndRow = 5 }));
        Assert.Contains("Enrich(\"x\") returned 4 values for 5 rows", error.Message);
    }

    [Theory]
    [InlineData("desk", "has the name of column 'desk'")]
    [InlineData("Notional", "has the name of column 'notional'")]
    [InlineData("__sg", "reserved")]
    public void An_extra_needs_a_name_of_its_own(string name, string message)
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            TestGrids.Build("clash", g => g.FromItems(TestGrids.Trades).Enrich(name, (trades, _) => trades.Select(t => t.Id))));
        Assert.Contains(message, error.Message);

        var twice = Assert.Throws<InvalidOperationException>(() => TestGrids.Build("twice", g => g.FromItems(TestGrids.Trades)
            .Enrich("x", (trades, _) => trades.Select(t => t.Id)).Enrich("x", (trades, _) => trades.Select(t => t.Id))));
        Assert.Contains("two extras named 'x'", twice.Message);
    }

    [Fact]
    public async Task Http_rows_carry_the_extras_beside_the_columns()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddGrid("enriched", _ => TestGrids.Build("enriched", g => g.FromItems(TestGrids.Trades)
            .Enrich("workflow", (trades, _) => trades.Select(t => new TradeWorkItem(t.Notional > 0 ? ["Confirm", "Cancel"] : [], null)))));
        await using var app = builder.Build();
        app.MapServerGrids("/api/grids");
        await app.StartAsync();
        var http = app.GetTestClient();

        var schema = await http.GetFromJsonAsync<JsonObject>("/api/grids/enriched/schema");
        Assert.Equal(["workflow"], schema!["extras"]!.AsArray().Select(e => e!.GetValue<string>()));
        var columnCount = schema["columns"]!.AsArray().Count;

        var response = await http.PostAsJsonAsync("/api/grids/enriched/rows", JsonNode.Parse("""{"startRow":0,"endRow":3}"""));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var rows = await response.Content.ReadFromJsonAsync<JsonObject>();
        var first = rows!["rows"]![0]!.AsObject();
        Assert.Equal(columnCount + 1, first.Count);
        Assert.Equal(["Confirm", "Cancel"], first["workflow"]!["actions"]!.AsArray().Select(a => a!.GetValue<string>()));
        Assert.False(first["workflow"]!.AsObject().ContainsKey("hold")); // nulls are omitted, as elsewhere
        Assert.Null(rows["extras"]);

        var groups = await (await http.PostAsJsonAsync("/api/grids/enriched/rows", JsonNode.Parse("""{"groupBy":["desk"]}"""))).Content.ReadFromJsonAsync<JsonObject>();
        Assert.Null(groups!["groups"]![0]!["workflow"]);
    }
}
