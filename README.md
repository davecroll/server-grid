# ServerGrid

Packages for analytics grids where **all data stays on the server**. You define a grid once in .NET, pointed at any
data source, and show it with **AG Grid Enterprise** (Server-Side Row Model) in React/Next.js or with a **Blazor
Interactive Server** grid. The browser only ever asks for one block of rows or group rows at a time.

* Filtering (conditions plus Excel-style value lists), multi-sort, quick search, infinite scrolling.
* Server-side **row grouping and aggregation** (sum/avg/min/max/count) in the AG Grid front end; the Blazor grid
  filters, sorts and searches but does not group yet (see [Front ends](#front-ends)). Pivoting is not supported yet.
* One grid definition per data set. Sources that push every operation into the database: EF Core / any
  `IQueryable`, or **raw SQL over plain ADO.NET** (`FromSql`, no ORM). In-memory sources: a loader or a fixed
  collection. For anything else (a stored procedure, a REST API, a search engine), a `GridAdapter<T>` where you
  implement only the operations your source supports.
* Optional **memory cache**, switched on at registration (`AddGrid<T>().WithMemoryCache()`): rows are loaded once,
  shared by all users, and filtered, sorted and grouped in memory. Quick search still runs in the database.
* **Quick search** out of the box ("contains" on text columns), or your own search on the source, written in its
  language (a LINQ expression, SQL), e.g. Postgres trigram similarity so misspelled names are found, closest first.
* **Links**: cells can link to other pages (`/traders/{traderId}`), with the id carried in rows but not shown.
* **Pages stay in charge of presentation**: headers, formats, renderers, page-only columns (an "Actions" column),
  page filters (a desk picker above the grid) and the toolbar's parts (the search box anywhere on the page), within
  what the server allows.
* **Row extras** (`Enrich`): values your code computes for each page of rows after the source reads it, e.g. the
  actions a workflow service allows on each item, rendered as buttons. Computed per request, never cached.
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

* **api**: the Blazor examples (home page `/`), trader pages at `/traders/{id}`, the HTTP API at `/api/grids`, and an
  interactive API reference (Scalar) at `/scalar`, which is linked from the dashboard and available in Development only.
* **web**: the same examples with React and AG Grid, each linking to its Blazor version and back.

AG Grid Enterprise runs unlicensed, which shows a watermark and console banner. Set `NEXT_PUBLIC_AG_GRID_LICENSE_KEY`
on the web app to remove them.

Both home pages list the same examples, one page each, led by how its grid reads its data. Each page says what else it
shows off and where its source is, and links to its version in the other app. The lists are
`samples/sample-web/lib/examples.ts` and `samples/ServerGrid.Sample.Api/Components/Examples.cs`.

| Data access | Example | Also shows |
|---|---|---|
| EF Core | **Trades** (`/grids/trades`): LINQ over `Trade` and its navigations to traders, counterparties and instruments, translated to SQL. | Column filters and value lists, sorting, grouping and aggregation (AG Grid), quick search by trigram similarity, links to trader pages, the memory cache. |
| EF Core | **Page filters and a search box placed by the page** (`/examples/page-filters`): the trades grid. | [Page filters](#page-filters) (desk, date, open only), the grid's [search box placed among them](#toolbar-and-search), a toolbar laid out and restyled by the page, a page-only Details column. |
| EF Core | **Workflow actions on each row** (`/examples/row-extras`): open trades, never cached. | [Row extras](#row-extras-enrich): buttons for the actions a workflow service allows on each trade. A trade over its desk's limit must be escalated and released before it can be confirmed. Actions change the trade in Postgres (escalations are kept in memory only). |
| Raw SQL | **Trades over raw SQL** (`/grids/trades-sql`): one hand-written query through Npgsql (`ServerGrid.Sql`), with filters, sorts, paging and grouping added around it. | The same columns and behaviour as the EF Core grid; the trigram search written in SQL; the memory cache. |
| GridAdapter | **Traders from a service method** (`/grids/traders`): an adapter over an existing service method with its own criteria object ([Bespoke sources](#bespoke-sources-gridadaptert)). | Capabilities limited to what the service supports; its Blazor page, `TradersPage.razor`, is the plain typed page to copy. |

`Grids:MemoryCache` in `appsettings.json` (on by default) holds the two trades grids in memory, reloaded every 5
minutes; set it to `false` to send every operation to Postgres. Either way quick search runs in Postgres and finds
trader names, typos allowed (`pg_trgm` similarity): "Elijah Andersen" finds Elijah Anderson, closest first.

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
        .FromDbContext((TradesDb db) => db.Trades, options => options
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

* **Columns are an allowlist.** Only columns you declare leave the server, and `RowKey` (required) must be one of them.
  A column says what it supports (`Sortable`, `Filterable`, `Groupable`, `Searchable`, `Aggregations`) and how it
  looks by default (`Header`, `Width`, `Format`, `Pinned`, `Hidden`); pages can restyle it.
* `LinkTo(value, template)` adds the link target (here `traderId`) to every row as an auxiliary value: it is sent
  with the rows but never shown, sorted or filtered. `Link(template)` uses columns that are already in the grid.
* **Every grid is built when the app starts**, so a mistake (a missing source, a row key that is not a column, a
  computed column a SQL query cannot fill) stops it with a message naming the grid, instead of failing a request.

## Sources

A grid gets its rows from one source. Those that query a database push every operation (filter, sort, page, group,
value lists) into it.

### EF Core: `FromDbContext`

As in the grid above. `FromDbContext` needs `AddDbContextFactory<TDb>` (or the pooled variant): each grid call gets
its own short-lived context, because a grid runs several queries at once. Text filters match case-insensitively with
`lower(col) LIKE lower(pattern)` on any provider; `UseLike` swaps in the provider's own, here Postgres `ILIKE`.

Columns may read through navigations (`t => t.Trader.Name`): rows are projected into a new `Trade` so EF loads them,
which needs a parameterless constructor and settable members (checked at startup). Owned and complex types come with
their row and need neither. Rows carry only what the columns read, so put anything a page shows in a column (hidden
if need be).

### Raw SQL: `FromSql`

The same grid without an ORM (`ServerGrid.Sql`, any ADO.NET provider). The query returns one column per grid column,
named by its key; the grid wraps it as a subquery and adds `WHERE`, `ORDER BY`, `LIMIT/OFFSET` and `GROUP BY`, with
every value sent as a parameter. Each result row becomes a `Trade` by writing every column's value to the member its
selector reads (the `trader` column sets `Trade.Trader.Name`):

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

Positional records are created through their constructor. A row type that cannot be filled this way (a computed
column, a read-only member) stops the app at startup with the reason; pass a read function,
`FromSql(database, sql, reader => new Trade { ... }, options => ...)`, to map rows yourself. PostgreSQL and SQLite
are built in; for another database set `options.Dialect`, or the app stops at startup. With
`FromSql(openConnection, sql, ...)`, which opens connections per caller (a database per tenant), that check and a
misnamed column only show up on the first request.

### In memory: `FromItems` and `FromLoader`

For data that is small or slow to query. `FromLoader` runs your loading code once per tenant (or once, without
`PartitionBy`) and again every `RefreshInterval`; every query is answered in .NET from its rows. `FromItems` serves a
fixed collection.

```csharp
public sealed class DesksGrid(DeskService desks) : GridConfiguration<Desk>
{
    public override string Id => "desks";

    protected override void Configure(GridBuilder<Desk> grid) => grid
        .RowKey(d => d.Code)
        .Column(d => d.Code)
        .Column(d => d.Name)
        .FromLoader(async (context, ct) => await desks.ListAsync(ct), options => options.RefreshInterval = TimeSpan.FromMinutes(10));
}
```

Text filters and search ignore case; `options.QuickSearch(match, rank)` replaces the default search, run in .NET.

### Other `IQueryable`: `FromQueryable`

For a LINQ provider other than EF Core (use `FromDbContext` for EF Core: it adds async queries, case-insensitive
matching and the startup checks). Queries run synchronously, and text matching is `string.Contains` and friends, so
case sensitivity is the provider's; set `options.StringMatcher` to change it.

### Bespoke sources: `GridAdapter<T>`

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
                case ConditionFilter { Column: "notional" } c:   // Range: a helper in the sample narrowing (min, max)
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

### Memory cache: `WithMemoryCache`

Any database grid can be held in memory, decided where it is registered:
`AddGrid<TradesGrid>().WithMemoryCache(o => o.RefreshInterval = ...)`.

* **Without it** every request runs against the source: one SQL query per block (counts and group lists are cached
  for 30 seconds).
* **With it** the grid's rows are loaded once per instance (shared by every user, or per tenant with `PartitionBy`)
  and refreshed in the background. Filtering, sorting, grouping and value lists run in memory. Quick searches go to
  the source, so search results are the same with or without the cache. After changing the data, call
  `IGridRegistry.Invalidate("trades")` to reload it on the next request. Loads and failed refreshes are logged
  (category `ServerGrid.MemoryCache`); a failed refresh keeps the earlier data. Equal strings are stored once, and EF Core
  loads with identity resolution (one `Trader` object per trader), which keeps the copy small: about 35 MB for the
  100k-trade sample.
* `FromItems` and `FromLoader` grids are in memory already, so `WithMemoryCache()` on them is an error; set their
  `RefreshInterval` in the grid.

## Quick search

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

## Front ends

### What the server decides, what the page decides

The **server** decides what it has to enforce or run: which columns exist and leave the server, the row key and data
types, what can be sorted, filtered, grouped and searched, the limits, the search and who may open the grid. The
**page** decides how it looks and behaves: headers, formats, widths, renderers, which columns show and in what order,
its own extra columns, the toolbar, events, and filters of its own. A page can narrow what the server allows (no
sorting on this column, only this desk) but never widen it: the server validates every request against the schema.

| | React (AG Grid) | Blazor |
|---|---|---|
| Restyle a column | `columnOverrides={{ key: { ... } }}` (any AG Grid `ColDef`) | `<GridColumn Key="..." Header Width Format CellTemplate ...>` |
| Turn sorting or filtering off | `sortable: false`, `filter: false` in an override | `Sortable="false"`, `Filterable="false"` |
| Reorder, drop or add columns | `customizeColumns={(columns, schema) => [...]}` | page-only `<GridColumn>` (no `Key`); order follows the schema |
| Page filters | `externalFilter={...}` | `ExternalFilter="..."` |
| Toolbar parts anywhere on the page | `<GridSearch grid={grid} />`, `useGridSearch(grid)` | `<GridSearch Grid="_handle" />` |
| Your own toolbar layout | `toolbar={(grid) => ...}` | `<Toolbar>...</Toolbar>` |
| Extra toolbar content | `toolbarContent` | `<ToolbarContent>` |
| Restyle the toolbar | your CSS on `sg-` classes; `--sg-*` properties | `--sg-*` properties; `::deep` rules |
| Links | anchors, or `renderLink` for the router's link | anchors, or a `CellTemplate` |
| Grouping and aggregation | yes | not yet |
| Pinning | left and right | left only |
| Number and date formats | `locale` (default `en-US`) | the server's `CurrentCulture` |

### Page filters

Controls of the page's own (a desk picker, a date range, "open trades only") filter the grid through an external
filter: it is ANDed with the grid's column filters on every request, value lists included, and "Clear filters" leaves
it alone. Build it from condition and set filters on schema columns; the grid reloads when its value changes, so a new
object on every render is fine.

```tsx
const externalFilter = allOf([
  desk ? { type: 'set', column: 'desk', values: [desk] } : null,
  from ? { type: 'condition', column: 'tradeDate', operator: 'greaterThanOrEqual', value: from } : null,
]);
return <ServerGrid gridId="trades" externalFilter={externalFilter} />;
```

```razor
<ServerGrid TItem="Trade" Grid="trades" ExternalFilter="@(new SetFilter("desk", [_desk]))" />
```

The page-filters example in both sample apps
([PageFiltersExample.tsx](samples/sample-web/app/examples/page-filters/PageFiltersExample.tsx),
[PageFiltersExample.razor](samples/ServerGrid.Sample.Api/Components/Pages/PageFiltersExample.razor)) is the page to
copy.

### Toolbar and search

The toolbar is made of parts: title, search box, status (row count) and "Clear filters". By default the grid lays them
out itself. A page that wants another layout places the same parts where it likes, such as the search box among its
page filters, or wires a box of its own to the grid. Either way it is the grid's one search: "Clear filters" empties
it, and the grid searches once typing pauses.

```tsx
// React: make the grid in the page, then place its parts anywhere.
const grid = useServerGrid({ gridId: 'trades', externalFilter });
return (
  <>
    <form className="filters">
      <GridSearch grid={grid} className="my-search" placeholder="Search traders…" />
      {/* or a box of your own: <input {...useGridSearch(grid).inputProps} className="my-search" /> */}
      ...
    </form>
    <ServerGrid grid={grid} toolbar={(g) => <><GridStatus grid={g} /><GridClearFilters grid={g} /></>} />
  </>
);
```

```razor
@* Blazor: give the grid a handle, and its parts the same handle. *@
<GridSearch Grid="_trades" class="my-search" Placeholder="Search traders…" />
<ServerGrid TItem="Trade" Grid="trades" Handle="_trades">
    <Toolbar><GridStatus /> <GridClearFilters /></Toolbar>   @* parts inside the grid find it themselves *@
    <ChildContent>...columns...</ChildContent>
</ServerGrid>
@code { private readonly GridHandle _trades = new(); }
```

`toolbar={false}` (React) or `ShowToolbar="false"` (Blazor) drops the toolbar. When the search text lives elsewhere,
such as in the URL, pass it in: `quickSearch` with `onQuickSearchChange` (React), `@bind-QuickSearch` (Blazor). In
Blazor, a `<Toolbar>` replaces the title, search, status and "Clear filters"; the grid's own "Clear sort" and "Columns"
stay at its end.

**Styles.** In React the component's default styles have no specificity (`:where()`), so any rule of the page's own on
the `sg-` classes wins, without `!important`; `unstyled` leaves them out. Both front ends read CSS custom properties
for the common things, set on the grid or any element around it:

```css
.my-grid { --sg-accent: #0f766e; --sg-border: #d0d7de; --sg-radius: 4px; }
```

React: `--sg-accent`, `--sg-border`, `--sg-radius`, `--sg-muted`, `--sg-error`, `--sg-gap`, `--sg-font-size`,
`--sg-control-bg`, `--sg-control-padding` (the parts' styles apply inside `.sg-server-grid`; style parts placed
elsewhere yourself). Blazor: `--sg-font`, `--sg-fg`, `--sg-bg`, `--sg-accent`, `--sg-border`, `--sg-radius`,
`--sg-toolbar-bg`, `--sg-control-border`, `--sg-control-radius`, `--sg-control-height`, `--sg-cell-border`, `--sg-link`,
`--sg-header-bg`, `--sg-header-fg`, `--sg-row-hover`, `--sg-row-alt`, `--sg-selected-row`; the parts keep their look
outside the grid, and take the properties from any element around them. For anything else, write `::deep` rules in the
page's isolated CSS from an element of the page around the grid (`CssClass` adds classes to the grid's root).
AG Grid's own look is set by its theme (`gridOptions.theme`).

### Row extras: `Enrich`

Some of what a page needs about a row is not in the source: what a workflow engine allows on each item, a price from
a pricing service, a permission check. `Enrich` computes it for each page of rows, once per page, after the source
(or the memory cache) has read them:

```csharp
.Enrich("workflow", async (trades, context, ct) =>
{
    var workflow = context.Services.GetRequiredService<TradeWorkflow>(); // the request's services: scoped is fine
    var work = await workflow.GetWorkAsync(trades, context.User, ct);  // one call for the whole page
    return trades.Select(t => work[t.Id]);                             // one value per row, in row order
})
```

* The value is any JSON value (a string array, a record). It travels in each row under its name, beside the columns,
  and the schema lists it in `extras`.
* It is not a column: it cannot be sorted, filtered, grouped or searched, and group rows have none. Filter on the
  columns it is derived from instead (a status, a desk).
* It runs on every request and is never cached, so it is always current and may depend on the caller
  (`context.User`), while the rows, counts and caches stay shared.
* Its name must differ from every column key; the grid fails at startup otherwise.

Pages render it in a column of their own and run the actions themselves (an endpoint of yours, or a service call),
then refresh the grid:

```tsx
// React: the extra is in the row data
const customizeColumns = useCallback((columns: ColDef[]) => [...columns, {
  colId: 'actions', headerName: 'Actions',
  cellRenderer: ({ data, api }) => data?.workflow?.actions.map((action: string) =>
    <button key={action} onClick={() => run(data.id, action).then(() => api.refreshServerSide())}>{action}</button>),
}], []);
```

```razor
@* Blazor: ask the grid for a row's extra *@
<ServerGrid @ref="_grid" TItem="Trade" Grid="trade-queue">
    <GridColumn Header="Actions">
        <CellTemplate>
            @foreach (var action in _grid.Extra<TradeWorkItem>(context, "workflow")?.Actions ?? [])
            {
                <button @onclick="() => RunAsync(context, action)">@action</button>
            }
        </CellTemplate>
    </GridColumn>
</ServerGrid>
```

The row-extras example in both sample apps
([RowExtrasExample.tsx](samples/sample-web/app/examples/row-extras/RowExtrasExample.tsx),
[RowExtrasExample.razor](samples/ServerGrid.Sample.Api/Components/Pages/RowExtrasExample.razor), with
[TradeQueueGrid.cs](samples/ServerGrid.Sample.Api/Grids/TradeQueueGrid.cs) and
[TradeWorkflow.cs](samples/ServerGrid.Sample.Api/Data/TradeWorkflow.cs)) is the page to copy: trades over their
desk's limit must be escalated before they can be confirmed, which only the workflow service knows.

### React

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
can be customised per key, e.g. `columnOverrides={{ side: { cellRenderer: SideBadge } }}`, and the whole list with
`customizeColumns`, e.g. to add an "Actions" column first; columns the schema lacks are display-only, and none can
gain sorting or filtering the server does not allow. Pass both as stable references. Other AG Grid options go in
`gridOptions` (a stable reference): event handlers there run after the component's own, `defaultColDef` is merged,
and `cacheBlockSize` is capped at the grid's limit. With the `useServerGrid` hook, spread its `gridProps` alone,
`<AgGridReact {...gridProps} />`, and pass options through `gridOptions` too: a prop after the spread replaces the
hook's. `onError(error, context)` reports failures, with `context.kind` of `'schema'`, `'rows'` or `'values'`.

Link columns render plain anchors with the `sg-link` class. To navigate client-side, pass `renderLink`, which is
given the `href`, `className` and text of each link: `renderLink={(link) => <Link {...link} />}` with Next.js, or
`({ href, ...rest }) => <Link to={href} {...rest} />` with React Router. `locale` sets the number formatting of cells
and the row count (default `en-US`, so server and browser render the same), and `searchPlaceholder` the default
toolbar's search placeholder. The toolbar's parts and styles: [Toolbar and search](#toolbar-and-search).

### Blazor (Interactive Server)

The grid is an Interactive Server component: register `AddRazorComponents().AddInteractiveServerComponents()`, add
`@using ServerGrid.Blazor` to `_Imports.razor`, and render the page interactively (`@rendermode InteractiveServer`,
or on `<Routes>` for the whole app). It reads rows in process, so it needs no HTTP endpoints.

```razor
<ServerGrid TItem="Trade" Grid="trades">
    <GridColumn Property="@(t => t.Side)"><CellTemplate>@context.Side</CellTemplate></GridColumn>
    <GridColumn Pinned="true" Width="90">   @* no Key or Property: a page-only column *@
        <CellTemplate><button @onclick="() => Open(context)">Details</button></CellTemplate>
    </GridColumn>
</ServerGrid>
```

A `GridColumn` with a `Key` or `Property` restyles that schema column; one with neither is a page-only column, shown
after the schema's (first when pinned), never sorted or filtered. `ToolbarContent` adds to the toolbar and `Toolbar`
replaces its parts ([Toolbar and search](#toolbar-and-search)); as child elements they need the columns inside
`<ChildContent>`, as for any component with two templates. `OnRowClick`
reports the clicked row. Rows carry only what the grid's columns read (from EF Core and SQL sources), so a
`CellTemplate` should read other members through a column of their own, hidden if need be.

## OpenAPI

`AddServerGrids()` lists the registered grid ids on the `gridId` parameter and documents the protocol's enums as the
camelCase strings sent on the wire. An app that calls `AddOpenApi()` must reference `Microsoft.AspNetCore.OpenApi`
itself, because that package's source generator needs per-project setup.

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
  non-schema properties never leave the server. Grids can require an authorization policy.
* **Grids are shared read projections.** Every caller sees the same data, and caches (counts, group lists, in-memory
  data) are shared by all users; the server keeps no per-user state. Control *who* can open a grid with
  `RequireAuthorization(policy)` (enforced by the HTTP endpoints and the Blazor component alike), not *which rows* each
  user gets: a query that filters rows per user would share one user's counts and totals with everyone. When data
  differs per tenant, `PartitionBy((user, services) => tenantId)` keeps one cache per tenant. Each instance of the API has its own memory cache and refreshes it on its own schedule, so two instances can
  briefly serve different snapshots.
* **Next.js rewrites.** `/api/grids/*` is proxied to `API_URL`, which is fixed when the Next server starts.
  That's fine under Aspire; for production, consider a route-handler proxy.
