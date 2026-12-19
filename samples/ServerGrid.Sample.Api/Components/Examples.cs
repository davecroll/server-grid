namespace ServerGridSample.Components;

/// <summary>An example: one page over one of the registered grids.</summary>
/// <param name="Path">The page, the same in both apps.</param>
/// <param name="DataAccess">How the grid reads its data: the main thing the example shows.</param>
/// <param name="DataAccessDetail">The builder call behind it, and what it does.</param>
/// <param name="Features">What else the example shows off, as named in the README.</param>
/// <param name="Sources">The grid's definition and the page, from the repository root (the Blazor page where there is one).</param>
public sealed record Example(
    string Path, string Title, string DataAccess, string DataAccessDetail, string[] Features, string GridId, string[] Sources);

/// <summary>The sample's examples, in both apps (the React app lists the same ones in lib/examples.ts).</summary>
public static class Examples
{
    public static readonly Example[] All =
    [
        new("/grids/trades", "Trades", "EF Core",
            "FromDbContext: LINQ over the entities and their navigations, translated to SQL.",
            ["column filters and value lists", "multi-sort", "quick search by trigram similarity (typos allowed)",
             "links to trader pages", "memory cache (Grids:MemoryCache)"],
            "trades",
            ["samples/ServerGrid.Sample.Api/Grids/TradesGrid.cs", "samples/ServerGrid.Sample.Api/Components/Pages/GridPage.razor"]),
        new("/examples/page-filters", "Page filters and a search box placed by the page", "EF Core",
            "FromDbContext: the trades grid, narrowed by the page.",
            ["page filters (ExternalFilter): desk, date, open trades only", "the grid's search box placed among them (GridSearch, GridHandle)",
             "a toolbar laid out (Toolbar) and restyled by the page", "a page-only Details column"],
            "trades",
            ["samples/ServerGrid.Sample.Api/Components/Pages/PageFiltersExample.razor", "samples/ServerGrid.Sample.Api/Grids/TradesGrid.cs"]),
        new("/examples/row-extras", "Workflow actions on each row", "EF Core",
            "FromDbContext over open trades, never cached.",
            ["row extras (Enrich): actions from a workflow service outside the database", "action buttons in a page-only column (Extra<T>)",
             "refresh after an action"],
            "trade-queue",
            ["samples/ServerGrid.Sample.Api/Components/Pages/RowExtrasExample.razor",
             "samples/ServerGrid.Sample.Api/Grids/TradeQueueGrid.cs",
             "samples/ServerGrid.Sample.Api/Data/TradeWorkflow.cs"]),
        new("/grids/trades-sql", "Trades over raw SQL", "Raw SQL",
            "FromSql: one hand-written query through ADO.NET; filters, sorts, paging and grouping are added around it.",
            ["the same columns and behaviour as the EF Core grid", "trigram search written in SQL", "memory cache (Grids:MemoryCache)"],
            "trades-sql",
            ["samples/ServerGrid.Sample.Api/Grids/TradesSqlGrid.cs"]),
        new("/grids/traders", "Traders from a service method", "GridAdapter",
            "An adapter over an existing service method: filters, sort and paging become its criteria object.",
            ["capabilities: only what the service supports (no grouping or value lists)", "quick search by the service",
             "a typed page (TradersPage.razor)"],
            "traders",
            ["samples/ServerGrid.Sample.Api/Grids/TradersGrid.cs", "samples/ServerGrid.Sample.Api/Components/Pages/TradersPage.razor"]),
    ];

    /// <summary>The example at <paramref name="path"/> (e.g. <c>/grids/trades</c>), if there is one.</summary>
    public static Example? At(string path) => All.FirstOrDefault(e => e.Path == path);
}
