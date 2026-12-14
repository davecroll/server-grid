# ServerGrid

Packages for analytics grids where **all data stays on the server**. You define a grid once in .NET, pointed at any
data source, and show it with **AG Grid Enterprise** (Server-Side Row Model) in React/Next.js or with a **Blazor
Interactive Server** grid. The browser only ever asks for one block of rows or group rows at a time.

* Filtering (conditions plus Excel-style value lists), multi-sort, quick search, infinite scrolling.
* Server-side **row grouping and aggregation** (sum/avg/min/max/count). Pivoting is not supported yet.
* One grid definition per data set. Sources that push every operation into the database: EF Core / any
  `IQueryable`, or **raw SQL over plain ADO.NET** (`FromSql`, no ORM). In-memory sources: a loader or a fixed
  collection. For anything else (a stored procedure, a REST API, a search engine), a `GridAdapter<T>` where you
  implement only the operations your source supports.
* Optional **memory cache**, switched on at registration (`AddGrid<T>().WithMemoryCache()`): rows are loaded once,
  shared by all users, and filtered, sorted and grouped in memory. Quick search still runs in the database.
* **Quick search** out of the box ("contains" on text columns), or your own search on the source, written in its
  language (a LINQ expression, SQL), e.g. Postgres trigram similarity so misspelled names are found, closest first.
* **Links**: cells can link to other pages (`/traders/{traderId}`), with the id carried in rows but not shown.
* One validated, UI-independent wire protocol ([docs/PROTOCOL.md](docs/PROTOCOL.md)), shared by both front ends.

Architecture and UML diagrams: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).

## Layout

```
src/
  ServerGrid.Abstractions        protocol, IGridDataSource, schema, registry, query validation
  ServerGrid.Core                GridBuilder<T>, GridConfiguration<T>, GridAdapter<T>; IQueryable / in-memory sources, memory cache
  ServerGrid.EntityFrameworkCore FromDbContext(), async execution, LIKE/ILIKE matching
  ServerGrid.Sql                 FromSql(): raw SQL over ADO.NET (PostgreSQL, SQLite; pluggable dialect)
  ServerGrid.AspNetCore          MapServerGrids() HTTP endpoints
  ServerGrid.Blazor              <ServerGrid TItem=...> Interactive Server component (Razor class library)
js/servergrid-ag-grid            @servergrid/ag-grid (+ /react): client, AG Grid mapping, SSRM datasource, hook, component
contracts/fixtures               AG Grid request → GridQuery fixtures, tested by both the JS and .NET suites
samples/
  ServerGrid.Sample.AppHost      Aspire: Postgres + API/Blazor + Next.js
  ServerGrid.Sample.Api          ASP.NET host: grid API, Blazor pages, EF Core and raw-SQL grids, 100k-row seed
  ServerGrid.Sample.ServiceDefaults
  sample-web                     Next.js App Router + AG Grid
tests/ServerGrid.Tests           xUnit: protocol, every source against the same expectations (SQLite), HTTP, Postgres
```

The packages are plain projects for now (no NuGet or npm publishing yet).

## Run the sample

You need the .NET 10 SDK, Node 20+ and Docker.

```bash
npm install
```

```bash
dotnet run --project samples/ServerGrid.Sample.AppHost
```

Aspire starts Postgres in a container (with a persistent volume), the API and the Next.js dev server, then opens the
dashboard. On first start the API seeds 120 traders, 20 counterparties, 30 instruments and 100,000 trades
(`Seed:TradeCount`). A database from an older version of the sample (without the `traders` table) is rebuilt. From the
dashboard:

* **api**: Blazor grids at `/grids/{id}`, trader pages at `/traders/{id}`, the HTTP API at `/api/grids`, and an interactive API reference (Scalar) at
  `/scalar`, which is linked from the dashboard and available in Development only.
* **web**: the Next.js + AG Grid app (same grids and trader pages).

AG Grid Enterprise runs unlicensed, which shows a watermark and console banner. Set `NEXT_PUBLIC_AG_GRID_LICENSE_KEY`
on the web app to remove them.

The sample registers the same trades grid twice, to show both ways of querying a database, and a third grid over a
source the grid cannot query itself:

| Grid | Source |
|---|---|
| `trades` | EF Core: LINQ over `Trade` with navigations to traders, counterparties and instruments, translated to SQL. |
| `trades-sql` | Raw SQL through Npgsql (`ServerGrid.Sql`): one hand-written query, with filters, sorts, paging and grouping added around it. |
| `traders` | A `GridAdapter` over an existing service method with its own criteria object (see [Bespoke data sources](#bespoke-data-sources)). Its Blazor page, `TradersPage.razor`, is the plain typed page to copy. |

The two trade grids have the same columns and behaviour. `Grids:MemoryCache` in `appsettings.json` (on by default) holds them in
memory, reloaded every 5 minutes; set it to `false` to send every operation to Postgres. Either way quick search runs
in Postgres and finds trader names, typos allowed (`pg_trgm` similarity): "Mia Jonson" finds Mia Johnson, closest
first. Trader names link to `/traders/{id}`.

## Define a grid

One class per grid. The grid says what the data is; whether it is cached is decided when it is registered.

```csharp
public sealed class TradesGrid : GridConfiguration<Trade>
{
    public override string Id => "trades";

    protected override void Configure(GridBuilder<Trade> grid) => grid
        .Title("Trades")
        .RowKey(t => t.Id)
        .Column(t => t.Id, c => c.Header("Trade #").Pinned())
        .Column("trader", t => t.Trader.Name, c => c.Groupable().LinkTo(t => t.Trader.Id, "/traders/{id}"))
        .Column(t => t.Desk, c => c.Groupable())
        .Column(t => t.Notional, c => c.Format("N2").Aggregations(GridAggFunc.Sum, GridAggFunc.Avg))
        .FromDbContext<Trade, TradesDb>(db => db.Trades, options => options
            .UseLike((s, p, e) => EF.Functions.ILike(s, p, e))   // Postgres ILIKE for filters and the default search
            .QuickSearch(                                        // optional: your own search, see below
                match: (t, term) => EF.Functions.TrigramsAreSimilar(t.Trader.Name, term) || EF.Functions.TrigramsAreWordSimilar(term, t.Trader.Name),
                rank: (t, term) => Math.Max(EF.Functions.TrigramsSimilarity(t.Trader.Name, term), EF.Functions.TrigramsWordSimilarity(term, t.Trader.Name))));
}
```

```csharp
// Program.cs (no EF Core here; that lives in the grid class and a data extension)
var trades = builder.Services.AddGrid<TradesGrid>();
if (builder.Configuration.GetValue<bool>("Grids:MemoryCache"))
    trades.WithMemoryCache(o => o.RefreshInterval = TimeSpan.FromMinutes(5));
builder.Services.AddOpenApi(o => o.AddServerGrids());   // optional: describe the grid endpoints
app.MapServerGrids("/api/grids");
app.MapOpenApi();                                       // + app.MapScalarApiReference() for a UI
```

* `FromDbContext` needs `AddDbContextFactory<TDb>` (or the pooled variant): each grid call gets its own short-lived
  context, because a grid runs several queries at once. Text filters match case-insensitively with
  `lower(col) LIKE lower(pattern)` on any provider; `UseLike` swaps in the provider's own, here Postgres `ILIKE`.
* **Without `WithMemoryCache`** every request runs against the source: for EF Core and raw SQL, one SQL query per
  block (counts and group lists are cached for 30 seconds).
* **With it** the grid's rows are loaded once per instance (shared by every user, or per tenant with `PartitionBy`)
  and refreshed in the background. Filtering, sorting, grouping and value lists run in memory. Quick searches go to
  the source, so search results are the same with or without the cache. After changing the data, call
  `IGridRegistry.Invalidate("trades")` to reload it on the next request. Loads and failed refreshes are logged
  (category `ServerGrid.MemoryCache`); a failed refresh keeps the earlier data. Equal strings are stored once, and EF Core
  loads with identity resolution (one `Trader` object per trader), which keeps the copy small: about 35 MB for the
  100k-trade sample.
* `LinkTo(value, template)` adds the link target (here `traderId`) to every row as an auxiliary value: it is sent
  with the rows but never shown, sorted or filtered. `Link(template)` uses columns that are already in the grid.

The same grid without an ORM, in raw SQL (`ServerGrid.Sql`, any ADO.NET provider). The query returns one column per
grid column, named by its key; the grid wraps it as a subquery and adds `WHERE`, `ORDER BY`, `LIMIT/OFFSET` and
`GROUP BY`, with every value sent as a parameter. Each result row becomes a `Trade` by writing every column's value to
the member its selector reads (the `trader` column sets `Trade.Trader.Name`):

```csharp
public sealed class TradesSqlGrid(NpgsqlDataSource database) : GridConfiguration<Trade>
{
    public override string Id => "trades-sql";

    protected override void Configure(GridBuilder<Trade> grid) => grid
        .AddTradeColumns()                              // the same columns as above
        .FromSql(database, """
            SELECT t.id, t.trade_date AS "tradeDate", tr.id AS "traderId", tr.name AS trader, t.desk, t.notional, ...
            FROM trades t JOIN traders tr ON tr.id = t.trader_id ...
            """,
            options => options.QuickSearch(
                match: "{trader} % @search OR {trader} %> @search",
                rank: "GREATEST(similarity({trader}, @search), word_similarity(@search, {trader}))"));
}
```

### Quick search

Without configuration, quick search finds rows where any text column contains the term (case-insensitive; opt a
column out with `c.Searchable(false)`). To search differently, give the source your own search. It **replaces** the
default and runs where the grid's queries run, in the source's own language:

| Source | Your search | Term |
|---|---|---|
| `FromDbContext` / `FromQueryable` | `options.QuickSearch(match: (t, term) => ..., rank: (t, term) => ...)` | parameter |
| `FromSql` | `options.QuickSearch(match: "SQL", rank: "SQL")`, `{columnKey}` for columns | `@search`, `@searchPattern` (`%term%`) |
| `FromItems` / `FromLoader` | `options.QuickSearch(...)`, as for `FromQueryable`, run in .NET | value |
| `GridAdapter<T>` | your `GetRowsAsync`, from `request.QuickSearch` | value |

`rank` is optional: when the user searches without sorting, rows come back best match first, ordered by the
database. When they sort, the sort wins and the search only filters. With the memory cache on, searches still go to
the source.

What you search decides speed: an OR across many columns of joined tables is evaluated on every row, while a
condition on one indexed column (a trigram index, a `tsvector`) can use the index.

Positional records are created through their constructor. A row type that cannot be filled this way (a computed
column, a read-only member) stops the app at startup with the reason; pass `read: reader => ...` to map rows yourself.
An unknown ADO.NET provider also fails at startup until you set `options.Dialect`.

`WithMemoryCache` works the same over a SQL grid. For data that is small or slow to query, `FromLoader(load)` runs
any loading code once and serves the grid from memory.

`AddServerGrids()` lists the registered grid ids on the `gridId` parameter and documents the protocol's enums as the
camelCase strings sent on the wire. An app that calls `AddOpenApi()` must reference `Microsoft.AspNetCore.OpenApi`
itself, because that package's source generator needs per-project setup.

React:

```tsx
'use client';
import { registerServerGridModules, ServerGrid } from '@servergrid/ag-grid/react';

// Registers AG Grid's modules once; without a license key Enterprise features show a watermark.
registerServerGridModules(process.env.NEXT_PUBLIC_AG_GRID_LICENSE_KEY);

export default function TradesPage() {
  return <ServerGrid gridId="trades" />;
}
```

The component fetches the schema and rows from `/api/grids`, so proxy that path to the API (the sample uses a Next.js
rewrite). The package ships TypeScript source for now, so list it in `transpilePackages` in `next.config`. Columns
can be customised per key, e.g. `columnOverrides={{ side: { cellRenderer: SideBadge } }}`. Other AG Grid options go in
`gridOptions` (a stable reference): event handlers there run after the component's own, `defaultColDef` is merged,
and `cacheBlockSize` is capped at the grid's limit. With the `useServerGrid` hook, spread its `gridProps` alone,
`<AgGridReact {...gridProps} />`, and pass options through `gridOptions` too: a prop after the spread replaces the
hook's. `onError(error, context)` reports failures, with `context.kind` of `'schema'`, `'rows'` or `'values'`.

Link columns render plain anchors with the `sg-link` class. To navigate client-side, pass `renderLink`, which is
given the `href`, `className` and text of each link: `renderLink={(link) => <Link {...link} />}` with Next.js, or
`({ href, ...rest }) => <Link to={href} {...rest} />` with React Router. `locale` sets the number formatting of cells
and the row count (default `en-US`, so server and browser render the same), and `searchPlaceholder` the search box's
placeholder.

Blazor (Interactive Server):

```razor
<ServerGrid TItem="Trade" Grid="trades">
    <GridColumn Property="@(t => t.Side)"><CellTemplate>@context.Side</CellTemplate></GridColumn>
</ServerGrid>
```

## Bespoke data sources

When the built-in sources don't fit (a stored procedure that pages itself, a REST API, a search engine, an existing
service method), subclass `GridAdapter<T>`. You implement one method for rows. Grouping, value lists and counts are
optional, and you declare what you support. The sample's traders grid
([TradersGrid.cs](samples/ServerGrid.Sample.Api/Grids/TradersGrid.cs)) translates grid requests into the criteria of an
existing service:

```csharp
public sealed class TraderDirectoryAdapter(TraderDirectory directory) : GridAdapter<TraderSummary>
{
    public override GridCapabilities Capabilities => GridCapabilities.RowsOnly with { QuickSearch = true };

    protected override async ValueTask<GridPage<TraderSummary>> GetRowsAsync(GridRowsRequest request, GridContext context, CancellationToken ct)
    {
        var search = new TraderSearch { Text = request.QuickSearch, Skip = request.Skip, Take = request.Take };
        foreach (var term in GridFilter.AndTerms(request.Filter))   // the filter as AND-ed terms; an OR is refused
        {
            switch (term)
            {
                case ConditionFilter { Column: "name", Operator: FilterOperator.Contains, Value: string text }:
                    search.NameContains = text;
                    break;
                case ConditionFilter { Column: "notional" } c:
                    (search.MinNotional, search.MaxNotional) = Range(c, search.MinNotional, search.MaxNotional);
                    break;
                // ... one case per field the service can filter
                default:
                    throw Unsupported(term);   // 400: "This grid cannot filter Notional with "is greater than"."
            }
        }
        // ... map request.Sort to the service's sort
        var result = await directory.SearchAsync(search, ct);
        return new(result.Traders, result.Total);
    }
}

// in the grid's Configure: columns as usual (Filterable(false) on those the service cannot filter), then
    .FromAdapter<TraderDirectoryAdapter>()     // created once, with constructor injection
```

* **The request is flat**: filter, quick search, sort, skip and take. Group keys are already part of the filter,
  and the grid never asks for anything you didn't declare (the front ends hide it, and the server rejects it).
* **Filters** arrive as a tree of `AndFilter`, `OrFilter`, `ConditionFilter` and `SetFilter`, with values already of
  the column's type. `GridFilter.AndTerms(filter)` lists the terms of an AND-only filter, for sources that take one
  value per field; for a source with its own boolean query language, translate the tree recursively. Throw
  `Unsupported(term)` (or any `NotSupportedException`) for what your source cannot do: the user gets the message.
* **Optional overrides**: `CountAsync` when the page has no total; `GetGroupsAsync` returns every group of one level
  (the grid sorts and pages them); `GetValuesAsync` returns a filter's value list. Declaring grouping or value lists
  without overriding the method is an error when the grid is built.
* **Memory cache**: `WithMemoryCache()` on an adapter grid is an error unless the adapter sets `CanLoadAll`, because
  the cache asks for every row in one call.
* **Inline**: `FromPages((request, context, ct) => ...)` for a rows-only source in one function.

`IGridDataSource` remains for full control of the raw `GridQuery` (`FromSource(...)`, or
`services.AddGrid("id", sp => new GridDefinition { ... })` without typed columns).

## Tests

```bash
dotnet test tests/ServerGrid.Tests
```

Every source runs the same cases (raw SQL on SQLite). To also run them, and the trigram search, against Postgres with
the sample's EF Core and raw-SQL grids, point `SERVERGRID_TEST_POSTGRES` at a scratch database (it is recreated):

```bash
docker run -d --rm --name servergrid-test-pg -e POSTGRES_PASSWORD=test -p 127.0.0.1:55432:5432 postgres:18
```

```bash
SERVERGRID_TEST_POSTGRES="Host=127.0.0.1;Port=55432;Username=postgres;Password=test;Database=servergrid_tests" dotnet test tests/ServerGrid.Tests
```

```bash
npm test
```

## Notes

* **Security.** Every query is validated against the schema before reaching a source. Unknown columns, disallowed
  operators, bad values and oversized requests are rejected with HTTP 400. Rows are serialised column by column, so
  non-schema properties never leave the server. Grids can require an authorization policy. Every grid is built when
  the app starts, so a configuration mistake stops it with a clear message rather than failing the first request.
* **Grids are shared read projections.** Every caller sees the same data, and caches (counts, group lists, in-memory
  data) are shared by all users; the server keeps no per-user state. Control *who* can open a grid with
  `RequireAuthorization(policy)` (enforced by the HTTP endpoints and the Blazor component alike), not *which rows* each
  user gets: a query that filters rows per user would share one user's counts and totals with everyone. When data
  differs per tenant, `PartitionBy((user, services) => tenantId)` keeps one cache per tenant. Each instance of the API has its own memory cache and refreshes it on its own schedule, so two instances can
  briefly serve different snapshots.
* **Next.js rewrites.** `/api/grids/*` is proxied to `API_URL`, which is fixed when the Next server starts.
  That's fine under Aspire; for production, consider a route-handler proxy.
