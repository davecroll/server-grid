using ServerGrid;
using ServerGrid.AspNetCore;
using ServerGridSample.Components;
using ServerGridSample.Data;
using ServerGridSample.Grids;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();
builder.AddTradesDatabase();

// Each grid is registered on its own; the HTTP endpoints and the Blazor component find them by id. The two trade
// grids are the same grid over EF Core and over raw SQL. Caching is a deployment choice made here, not in the grids:
// Grids:MemoryCache in appsettings.json. Cached grids filter, sort and group in memory; quick search still runs in
// Postgres (trigram matching on trader names).
var trades = builder.Services.AddGrid<TradesGrid>();
var tradesSql = builder.Services.AddGrid<TradesSqlGrid>();
if (builder.Configuration.GetValue<bool>("Grids:MemoryCache"))
{
    trades.WithMemoryCache(options => options.RefreshInterval = TimeSpan.FromMinutes(5));
    tradesSql.WithMemoryCache(options => options.RefreshInterval = TimeSpan.FromMinutes(5));
}

// Trader totals from an existing service method (TraderDirectory.SearchAsync), through a GridAdapter.
builder.Services.AddGrid<TradersGrid>();

// Open trades with the actions a workflow service allows on each (Enrich). Never cached: it is a live work queue.
builder.Services.AddSingleton<TradeWorkflow>();
builder.Services.AddGrid<TradeQueueGrid>();

// OpenAPI document + Scalar UI (/scalar) for the grid endpoints.
builder.Services.AddOpenApi(options => options.AddServerGrids());

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(options =>
    {
        // Keep the diff pipeline flowing smoothly while a user scrolls quickly.
        options.MaxBufferedUnacknowledgedRenderBatches = 20;
    });

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseAntiforgery();

app.MapDefaultEndpoints();
app.MapServerGrids("/api/grids");      // used by the Next.js app
app.MapGet("/api/traders/{id:int}", async (int id, TraderDirectory traders, CancellationToken cancellationToken) =>
        await traders.FindAsync(id, cancellationToken) is { } trader ? Results.Ok(trader) : Results.NotFound())
    .WithSummary("Get a trader")
    .WithTags("Traders");
// Runs a workflow action from the trade queue (the AG Grid page; the Blazor page calls TradeWorkflow directly).
app.MapPost("/api/trade-queue/{id:int}/{action}", async (int id, string action, TradeWorkflow workflow, HttpContext http, CancellationToken cancellationToken) =>
        await workflow.RunAsync(id, action, http.User, cancellationToken)
            ? Results.NoContent()
            : Results.Problem(statusCode: StatusCodes.Status409Conflict, title: $"Trade {id} cannot be given '{action}' now.",
                detail: "Its state changed since the page loaded it. Refresh to see what it allows now."))
    .WithSummary("Run a workflow action on a queued trade")
    .WithTags("Trade queue");

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();                  // /openapi/v1.json
    app.MapScalarApiReference();       // /scalar
}

app.MapStaticAssets();
app.MapRazorComponents<App>()          // Blazor grids call the same grids in-process
    .AddInteractiveServerRenderMode();

app.Run();
