using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ServerGrid.AspNetCore;

namespace ServerGrid.Tests;

public class OpenApiTests
{
    [Fact]
    public async Task OpenApi_document_describes_the_grid_endpoints()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddGrid("trades", _ => TestGrids.Build("trades", b => b.FromItems(TestGrids.Trades)));
        builder.Services.AddGrid("traders", _ => TestGrids.Build("traders", b => b.FromItems(TestGrids.Trades)));
        builder.Services.AddOpenApi(o => o.AddServerGrids());
        await using var app = builder.Build();
        app.MapServerGrids("/api/grids");
        app.MapOpenApi();
        await app.StartAsync();

        var json = await app.GetTestClient().GetStringAsync("/openapi/v1.json");
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "openapi.json"), json);
        var doc = JsonNode.Parse(json)!;

        var paths = doc["paths"]!.AsObject().Select(p => p.Key).Order().ToArray();
        Assert.Equal(["/api/grids", "/api/grids/{gridId}/rows", "/api/grids/{gridId}/schema", "/api/grids/{gridId}/values"], paths);

        var rows = doc["paths"]!["/api/grids/{gridId}/rows"]!["post"]!;
        var gridId = rows["parameters"]![0]!;
        Assert.Equal(["traders", "trades"], gridId["schema"]!["enum"]!.AsArray().Select(v => v!.GetValue<string>()));
        Assert.NotNull(rows["requestBody"]!["content"]!["application/json"]);
        Assert.NotNull(rows["responses"]!["200"]);
        Assert.NotNull(rows["responses"]!["400"]);

        var schemas = doc["components"]!["schemas"]!;
        Assert.Equal(["asc", "desc"], schemas["SortDirection"]!["enum"]!.AsArray().Select(v => v!.GetValue<string>()));
        Assert.Contains("equalTo", schemas["FilterOperator"]!["enum"]!.AsArray().Select(v => v!.GetValue<string>()));
        var query = schemas["GridQuery"]!["properties"]!.AsObject().Select(p => p.Key).ToArray();
        Assert.Contains("groupKeys", query);
        Assert.DoesNotContain("isGroupLevel", query);
        Assert.DoesNotContain("count", query);
    }
}
