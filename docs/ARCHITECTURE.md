# ServerGrid architecture

ServerGrid is a set of packages for building analytics grids where **all data stays on the server**: the browser only
ever asks for one block of rows (or group rows) at a time, described by a UI-independent query. Two front ends ship
today: AG Grid Enterprise (Server-Side Row Model) in React/Next.js over HTTP, and a Blazor Interactive Server grid
that calls the same grids in-process.

The diagrams below are Mermaid (they render on GitHub and in most Markdown viewers).

## Packages

```mermaid
flowchart LR
    subgraph dotnet[".NET packages (src/)"]
        ABS["ServerGrid.Abstractions<br/><i>protocol, contracts, registry</i>"]
        CORE["ServerGrid.Core<br/><i>GridBuilder / GridConfiguration / GridAdapter,<br/>IQueryable, in-memory, memory cache</i>"]
        EF["ServerGrid.EntityFrameworkCore<br/><i>async executor, LIKE/ILIKE,<br/>DbContext per call</i>"]
        SQL["ServerGrid.Sql<br/><i>FromSql: raw SQL over ADO.NET,<br/>SQL dialects</i>"]
        ASP["ServerGrid.AspNetCore<br/><i>MapServerGrids() endpoints</i>"]
        BLZ["ServerGrid.Blazor<br/><i>Interactive Server grid (RCL)</i>"]
    end
    subgraph js["JS package (js/)"]
        AG["@servergrid/ag-grid<br/><i>client, AG Grid mapping,<br/>SSRM datasource, colDefs</i>"]
        AGR["@servergrid/ag-grid/react<br/><i>useServerGrid, &lt;ServerGrid&gt;</i>"]
    end
    CORE --> ABS
    EF --> CORE
    SQL --> CORE
    ASP --> ABS
    BLZ --> ABS
    AGR --> AG
    AG -. "HTTP + JSON<br/>docs/PROTOCOL.md" .-> ASP
```

Dependency rules:

* **Abstractions depends on nothing** but `Microsoft.Extensions.DependencyInjection.Abstractions`. It owns the wire
  protocol, the `IGridDataSource` contract and the per-grid registry. Everything else depends on it.
* **Hosts never depend on data access.** `AspNetCore` and `Blazor` only see `GridDefinition` + `IGridDataSource`;
  they work equally with LINQ sources, hand-written SQL sources, or anything else.
* **Data access never depends on hosts.** `Core`, `EntityFrameworkCore` and `Sql` know nothing about HTTP or Blazor.
  `Sql` uses only `System.Data.Common` (any ADO.NET provider), not an ORM.
* **The JS package depends only on the protocol** (mirrored TypeScript types). Contract fixtures in
  `contracts/fixtures/` are asserted by both test suites so the two sides cannot drift.

## ServerGrid.Abstractions

```mermaid
classDiagram
    direction LR

    class IGridDataSource {
        <<interface>>
        +GridCapabilities Capabilities
        +GetRowsAsync(GridQuery, GridContext, CancellationToken) GridRowsResult
        +GetValuesAsync(GridValuesQuery, GridContext, CancellationToken) GridValuesResult
    }
    class IGridCacheControl {
        <<interface>>
        +Invalidate(string? partition)
    }
    class IGridRowAccessor {
        <<interface>>
        +GetValue(object row, string columnKey) object?
    }
    class DictionaryRowAccessor
    IGridRowAccessor <|.. DictionaryRowAccessor

    class IGridConfiguration {
        <<interface>>
        +string Id
        +Build(IServiceProvider) GridDefinition
    }
    class DelegateGridConfiguration
    IGridConfiguration <|.. DelegateGridConfiguration

    class IGridRegistry {
        <<interface>>
        +IReadOnlyCollection~string~ GridIds
        +Find(string id) GridDefinition?
        +Invalidate(string gridId, string? partition)
    }
    class GridRegistry
    IGridRegistry <|.. GridRegistry
    GridRegistry o-- "*" IGridConfiguration : builds once, at startup

    class GridDefinition {
        +GridSchema Schema
        +IGridDataSource DataSource
        +IGridRowAccessor RowAccessor
        +Type? RowType
        +Func PartitionBy
        +bool RequiresAuthentication
        +string? AuthorizationPolicy
        +GridLimits Limits
        +Func~GridCacheOptions, IGridDataSource~? CreateMemoryCache
        +WithMemoryCache(GridCacheOptions) GridDefinition
        +CreateContext(IServiceProvider, ClaimsPrincipal) GridContext
        +GetRowsAsync(GridQuery, GridContext) GridRowsResult
        +GetValuesAsync(GridValuesQuery, GridContext) GridValuesResult
        +NormalizeFilter(GridFilter?) GridFilter?
    }
    GridDefinition --> GridSchema
    GridDefinition --> IGridDataSource
    GridDefinition --> IGridRowAccessor
    GridDefinition ..> GridQueryNormalizer : validates every query

    class GridContext {
        +string GridId
        +IServiceProvider Services
        +ClaimsPrincipal User
        +string Partition
        +IDictionary Items
        +WithServices(IServiceProvider) GridContext
    }

    class GridSchema {
        +string Id
        +string? Title
        +string RowKey
        +IReadOnlyList~GridColumnSchema~ Columns
        +GridCapabilities Capabilities
        +GridLimits Limits
        +IReadOnlyList~string~ Extras
        +GetColumn(string key) GridColumnSchema
    }
    class GridColumnSchema {
        +string Key
        +string? Header
        +GridDataType DataType
        +Type? ClrType
        +bool Nullable
        +bool Sortable / Filterable / Groupable / Searchable
        +IReadOnlyList~GridAggFunc~ AggFuncs
        +IReadOnlyList~string~? EnumValues
        +string? Format
        +int? Width
        +bool Hidden
        +GridPinned? Pinned
        +string? Link
        +bool Auxiliary
    }
    class GridCapabilities {
        +bool Grouping
        +bool Aggregation
        +bool ValueLists
        +bool QuickSearch
    }
    GridSchema *-- "*" GridColumnSchema
    GridSchema --> GridCapabilities
    GridSchema --> GridLimits

    class GridQueryNormalizer {
        <<static>>
        +Normalize(GridQuery, GridSchema, GridLimits) GridQuery
        +Normalize(GridValuesQuery, GridSchema, GridLimits) GridValuesQuery
        +NormalizeFilter(GridFilter?, GridSchema, GridLimits) GridFilter?
    }
    class GridQueryException {
        +string? Column
        +object? Value
    }
    GridQueryNormalizer ..> GridQueryException : throws
```

### Query model (wire protocol)

```mermaid
classDiagram
    direction LR
    class GridQuery {
        +int StartRow
        +int EndRow
        +GridFilter? Filter
        +string? QuickSearch
        +IReadOnlyList~GridSort~ Sort
        +IReadOnlyList~string~ GroupBy
        +IReadOnlyList~object?~ GroupKeys
        +IReadOnlyList~GridAggregate~ Aggregates
        +IReadOnlyList~string~? Select
        +bool IncludeRowCount
        +bool IsGroupLevel
        +string? GroupColumn
        +EffectiveFilter() GridFilter?
        +ReferencedColumns() IEnumerable~string~
        +ViewKey() string
    }
    class GridValuesQuery {
        +string Column
        +GridFilter? Filter
        +bool IncludeOwnFilter
        +string? QuickSearch
        +string? Search
        +int Limit
        +EffectiveFilter() GridFilter?
    }
    class GridSort {
        +string Column
        +SortDirection Direction
    }
    class GridAggregate {
        +string Column
        +GridAggFunc Func
    }
    class GridFilter {
        <<abstract>>
        +All(filters)$ GridFilter?
        +Any(filters)$ GridFilter?
        +AndTerms(GridFilter?)$ GridFilter[]
        +ReferencedColumns() IEnumerable~string~
        +Without(string column) GridFilter?
        +Rewrite(condition, set) GridFilter?
        +ToKey() string
    }
    class AndFilter { +Filters }
    class OrFilter { +Filters }
    class ConditionFilter {
        +string Column
        +FilterOperator Operator
        +object? Value
        +object? Value2
    }
    class SetFilter {
        +string Column
        +IReadOnlyList~object?~ Values
        +bool Exclude
    }
    GridFilter <|-- AndFilter
    GridFilter <|-- OrFilter
    GridFilter <|-- ConditionFilter
    GridFilter <|-- SetFilter
    AndFilter o-- "*" GridFilter
    OrFilter o-- "*" GridFilter
    GridQuery --> GridFilter
    GridQuery *-- GridSort
    GridQuery *-- GridAggregate
    GridValuesQuery --> GridFilter

    class GridRowsResult {
        +IReadOnlyList~object~? Rows
        +IReadOnlyList~GridGroupRow~? Groups
        +long? RowCount
    }
    class GridGroupRow {
        +object? Key
        +long ChildCount
        +IReadOnlyDictionary Aggregates
    }
    class GridValuesResult {
        +IReadOnlyList~object~ Values
        +bool HasBlanks
        +bool Truncated
    }
    GridRowsResult *-- GridGroupRow
```

## ServerGrid.Core

`GridConfiguration<T>` is the unit of registration: one class per grid, built by a fluent `GridBuilder<T>`. The grid
describes its data (columns, links, source, and the source's quick search); whether it is held in memory is chosen when it is
registered (`AddGrid<T>().WithMemoryCache()`). Every source implements `IGridDataSource`, so decorators compose freely.

```mermaid
classDiagram
    direction TB
    class IGridConfiguration { <<interface>> }
    class GridConfiguration~T~ {
        <<abstract>>
        +string Id*
        #Configure(GridBuilder~T~)*
        +Build(IServiceProvider) GridDefinition
    }
    IGridConfiguration <|.. GridConfiguration~T~
    GridConfiguration~T~ ..> GridBuilder~T~ : creates

    class GridBuilder~T~ {
        +Title(string)
        +RowKey(Expression)
        +Column(Expression, Action~GridColumnBuilder~T~~)
        +FromQueryable(Func~GridContext, IQueryable~T~~)
        +FromItems(IEnumerable~T~)
        +FromLoader(load)
        +FromAdapter~TAdapter~()
        +FromPages(pages, quickSearch?, canLoadAll?)
        +FromSource(Func, canLoadAll?)
        +Decorate(Func)
        +RequireAuthorization(string?)
        +PartitionBy(Func)
        +Limits(GridLimits)
        +Build(IServiceProvider) GridDefinition
    }
    class GridColumnBuilder~T~ {
        +Header() DataType() Format() Width()
        +Hidden() Pinned() Sortable() Filterable()
        +Groupable() Searchable() Aggregations()
        +LinkTo(Expression value, string template)
        +Link(string template)
    }
    GridBuilder~T~ *-- "*" GridColumnBuilder~T~

    class GridAdapter~T~ {
        <<abstract>>
        +GridCapabilities Capabilities = RowsOnly
        +bool CanLoadAll = false
        #GridColumnMap~T~ Columns
        #GetRowsAsync(GridRowsRequest)* GridPage~T~
        #CountAsync(GridRowsRequest) long?
        #GetGroupsAsync(GridGroupsRequest) GridGroupRow[]
        #GetValuesAsync(GridValuesRequest) GridValuesResult
        #Unsupported(GridFilter term) NotSupportedException
    }
    class GridRowsRequest {
        +GridFilter? Filter
        +string? QuickSearch
        +GridSort[] Sort
        +int Skip
        +int Take
    }
    GridBuilder~T~ ..> GridAdapter~T~ : FromAdapter / FromPages
    GridAdapter~T~ ..> GridRowsRequest

    class GridColumnMap~T~ {
        +IReadOnlyList~LinqGridColumn~T~~ Columns
        +LinqGridColumn~T~ RowKey
        +SearchableColumns
    }
    class LinqGridColumn~T~ {
        +GridColumnSchema Schema
        +LambdaExpression Selector
        +Type ValueType
        +Func~T, object?~ Getter
    }
    class LinqRowAccessor~T~
    GridColumnMap~T~ *-- "*" LinqGridColumn~T~
    LinqRowAccessor~T~ --> GridColumnMap~T~
    IGridRowAccessor <|.. LinqRowAccessor~T~
    class IGridRowAccessor { <<interface>> }

    class GridExpressionBuilder~T~ {
        +BuildPredicate(GridFilter?, string? quickSearch) Expression
        +ApplySort(IQueryable~T~, sorts, tieBreaker, comparer) IQueryable~T~
        +Parameter(object?, Type) Expression
    }
    class IStringMatcher {
        <<interface>>
        +Build(member, term, StringMatchKind, parameter) Expression
    }
    class OrdinalIgnoreCaseMatcher
    class ProviderStringMatcher
    IStringMatcher <|.. OrdinalIgnoreCaseMatcher
    IStringMatcher <|.. ProviderStringMatcher
    GridExpressionBuilder~T~ --> IStringMatcher
    GridExpressionBuilder~T~ --> GridColumnMap~T~

    class IGridDataSource { <<interface>> }
    class IGridCacheControl { <<interface>> }

    class QueryableGridDataSource~T~ {
        +GridColumnMap~T~ Columns
        -Func~GridContext, QuerySource~T~~ query
        -MemoryCache counts and groups
    }
    class QueryableGridOptions {
        +IQueryExecutor Executor
        +IStringMatcher StringMatcher
        +TimeSpan ResultCacheDuration
        +GridCapabilities Capabilities
    }
    class QueryableGridOptions~T~ {
        +QuickSearch(match (t, term), rank? (t, term))
    }
    QueryableGridOptions <|-- QueryableGridOptions~T~
    class IQueryExecutor {
        <<interface>>
        +ToListAsync() LongCountAsync() AnyAsync()
    }
    class QuerySource~T~ {
        +IQueryable~T~ Query
        +DisposeAsync()
    }
    QueryableGridDataSource~T~ --> QueryableGridOptions
    QueryableGridOptions --> IQueryExecutor
    QueryableGridDataSource~T~ ..> QuerySource~T~ : one per call
    QueryableGridDataSource~T~ --> GridExpressionBuilder~T~

    class InMemoryGridDataSource~T~ {
        +Over(IGridDataSource, columns, options)$ InMemoryGridDataSource~T~
        -loader per partition
        -stale-while-revalidate refresh
        -shares equal strings on load
        -sends quick searches to the cached source
    }
    InMemoryGridDataSource~T~ --> IGridDataSource : cached source (load + quick search)
    class GridCacheOptions {
        +TimeSpan? RefreshInterval
        +int MaxCachedViews
    }
    class InMemoryGridOptions {
        +IComparer~string~ StringSortComparer
    }
    GridCacheOptions <|-- InMemoryGridOptions
    class InMemoryGridEngine~T~ {
        -T[] items
        -LRU views and group lists
    }
    InMemoryGridDataSource~T~ --> InMemoryGridOptions
    InMemoryGridDataSource~T~ *-- "1 per partition" InMemoryGridEngine~T~

    IGridDataSource <|.. QueryableGridDataSource~T~
    IGridDataSource <|.. InMemoryGridDataSource~T~
    IGridCacheControl <|.. QueryableGridDataSource~T~
    IGridCacheControl <|.. InMemoryGridDataSource~T~
```

### Bespoke sources: `GridAdapter<T>`

`IGridDataSource` takes the raw `GridQuery`: leaf or group level, group keys, aggregates, count and paging in one
call. `GridAdapter<T>` implements it and splits it into the operations a hand-written source actually has:

```mermaid
flowchart LR
    Q["GridQuery<br/>(validated against the schema)"] --> A{"GridAdapter&lt;T&gt;"}
    A -->|leaf rows| R["GetRowsAsync(filter incl. group path,<br/>quick search, sort, skip, take)"]
    R -->|"no total, full block"| C["CountAsync"]
    A -->|group level| G["GetGroupsAsync(column, filter, aggregates)<br/>→ all groups; the base sorts and pages"]
    V["GridValuesQuery"] --> GV["GetValuesAsync(column, other filters, search, limit)"]
```

* `Capabilities` defaults to rows only. The builder copies it into the schema (stripping `Groupable` and
  aggregations), so front ends hide what the adapter lacks and `GridQueryNormalizer` rejects it before the adapter
  runs. A declared capability whose method isn't overridden fails the build.
* The total comes from `GridPage.Total`, else from a short last block, else from `CountAsync`, else it is unknown and
  the client scrolls until a block comes back short.
* `FromAdapter<TAdapter>()` creates the adapter with `ActivatorUtilities`, so constructors take services. One
  instance serves one grid.

### Registration and caching

```mermaid
flowchart LR
    REG["services.AddGrid&lt;TradesGrid&gt;()"] -->|optional| WMC[".WithMemoryCache(o =&gt; ...)<br/><i>GridCacheRegistration</i>"]
    REG --> REGISTRY["GridRegistry<br/>(builds every grid once, at startup)"]
    WMC -. by grid id or class .-> REGISTRY
    REGISTRY --> BUILD["GridConfiguration.Build()<br/>→ GridDefinition"]
    BUILD -->|no cache registered| Q["source (+ decorators)"]
    BUILD -->|"cache registered:<br/>definition.WithMemoryCache(options)"| C["InMemoryGridDataSource.Over(source)"]
```

Grid classes never see the cache. `GridBuilder.Build()` returns the definition with its source and a
`CreateMemoryCache` factory; the registry calls it when the grid was registered with `WithMemoryCache()`. The factory
is null, so caching is an error, for grids that already run in memory and for sources that can't load every row in
one call: a paging API asked for rows 0 to `int.MaxValue` would be asked for everything.

| Source | Without `WithMemoryCache` | With `WithMemoryCache` |
|---|---|---|
| `FromQueryable` / `FromDbContext` | every query is SQL (counts and group lists cached briefly) | rows loaded once and queried in memory; quick search still SQL |
| `FromSql` | every query is SQL around your query | same as above |
| `FromAdapter` / `FromPages` | your adapter answers what it declares | only with `CanLoadAll`: loaded once; quick search still goes to the adapter |
| `FromSource(...)` / own `IGridDataSource` | your source answers everything | only with `canLoadAll: true`, as above |
| `FromLoader(load)` | in memory (the loader's rows; `RefreshInterval` in its options) | error: already in memory |
| `FromItems(...)` | in memory, used as is | error: already in memory |

The in-memory copy is shared by every user (one per `PartitionBy` value when set) and refreshed in the background on
`RefreshInterval` (stale-while-revalidate). On each load equal strings in text columns are replaced by one instance;
`FromDbContext` loads with identity resolution, so trades of one trader share one `Trader`. On the 100k-row sample
that takes the copy from 96 MB (rows as EF returns them without either) to about 35 MB.

### Memory cache: request routing

```mermaid
sequenceDiagram
    participant H as Host (HTTP / Blazor)
    participant D as GridDefinition
    participant M as InMemoryGridDataSource
    participant Q as Cached source (EF Core or SQL → Postgres)

    H->>D: GetRowsAsync(query)
    D->>D: normalise (columns, operators, typed values)
    D->>M: GetRowsAsync(query)
    alt query has a quick search
        M->>Q: GetRowsAsync(query)
        Note over Q: the grid's own search (e.g. trigrams), ranked,<br/>or by default contains on the text columns
        Q-->>M: rows / groups
    else everything else
        Note over M: first call per partition loads every row:<br/>source.GetRowsAsync(0..∞), then shares strings
        M->>M: filter / sort / page (or group + aggregate)
    end
    M-->>H: GridRowsResult
```

Quick search goes to the source because the source defines it: database collation, `ILIKE`, or the grid's own search
(`QuickSearch` on the source's options: LINQ expressions or SQL), such as trigram similarity. Results
are then the same with or without the cache, and searches don't fill the cache with one view per search term.

### Links

`LinkTo(t => t.Trader.Id, "/traders/{id}")` sets the column's `Link` to `/traders/{traderId}` and adds an auxiliary
`traderId` column: it is in every row sent to clients but is hidden, and cannot be sorted, filtered, grouped or
searched. Both front ends fill the template from the row (URL-encoded) and render an anchor; group rows are plain
text. `Link("/traders/{id}")` uses existing columns only. Every placeholder is checked against the columns at build.
In React, `renderLink` swaps the anchor for the router's link component (`LinkCell` calls it, reading the latest
function at render, so an inline one does not rebuild the columns); the plain-JS `LinkCellRenderer` is the default.

### Extras: `Enrich`

`Enrich(name, compute)` adds a `GridEnricher` to the definition and its name to `GridSchema.Extras`. The name must not
be a column key (case-insensitive, since rows are camelCase JSON) or start with `__` (AG Grid row fields of the
package's own). `GridDefinition.GetRowsAsync` runs the enrichers after the data source, so after the memory cache
too, and only when the result has leaf rows: one call per enricher per page, one after another (they may share the
request's scoped services), each returning one value per row (checked). The values go in `GridRowsResult.Extras`, by
name and row index, never onto the row objects, which a memory cache shares between requests. Nothing about extras is
cached. The HTTP rows writer appends them to each row's JSON after the columns; the Blazor grid keeps them beside its
window of rows, found by row reference, for `Extra<T>(row, name)`.

## ServerGrid.EntityFrameworkCore

```mermaid
classDiagram
    direction LR
    class EfCoreGridBuilderExtensions {
        <<static>>
        +FromDbContext~T,TDb~(GridBuilder~T~, Func~TDb, IQueryable~T~~, Action~QueryableGridOptions~)
        +FromDbContext~T,TDb~(GridBuilder~T~, Func~TDb, GridContext, IQueryable~T~~, ...)
        +UseLike~TOptions~(TOptions, Expression caseInsensitiveLike)
    }
    class EfCoreQueryExecutor
    class LikeStringMatcher {
        +Default$ LikeStringMatcher
        +LikeStringMatcher(Expression~Func~string,string,string,bool~~ like, bool lowerCase = false)
    }
    class IQueryExecutor { <<interface>> }
    class IStringMatcher { <<interface>> }
    IQueryExecutor <|.. EfCoreQueryExecutor
    IStringMatcher <|.. LikeStringMatcher
    EfCoreGridBuilderExtensions ..> EfCoreQueryExecutor
    EfCoreGridBuilderExtensions ..> LikeStringMatcher
    EfCoreGridBuilderExtensions ..> IDbContextFactory : CreateDbContext() per call
    class IDbContextFactory { <<EF Core>> }
```

`FromDbContext` creates a short-lived `DbContext` for each call from `IDbContextFactory<TDb>`, which is required (the
grid fails at startup without one): a grid runs blocks, counts and value lists at once, which one context cannot. It
uses `AsNoTrackingWithIdentityResolution`, EF's async APIs, and LIKE with escaped wildcards for case-insensitive text
matching: `lower(col) LIKE lower(p)` by default, or the provider's own case-insensitive LIKE with
`options.UseLike((s, p, e) => EF.Functions.ILike(s, p, e))` (Npgsql).

EF loads a navigation (`t.Trader`) only when the query asks for it, so rows are projected into a new row
(`new Trade { Id = x.Id, Trader = x.Trader, ... }`) assigning the members the columns read. That needs a parameterless
constructor and settable members; a grid with a column read through a navigation fails at startup without them. Which
members are navigations comes from the context's model: owned and complex types come with their row, so columns
read through them (`c => c.Address.City`) work on entities EF builds through a constructor or with private setters.

## ServerGrid.Sql

```mermaid
classDiagram
    direction LR
    class SqlGridBuilderExtensions {
        <<static>>
        +FromSql~T~(GridBuilder~T~, DbDataSource, string sql, Action~SqlGridOptions~)
        +FromSql~T~(GridBuilder~T~, DbDataSource, string sql, Func~DbDataReader,T~? read, Action~SqlGridOptions~)
        +FromSql~T~(GridBuilder~T~, Func~GridContext, DbConnection~ open, string sql, read?, configure)
    }
    class SqlRowMapper {
        <<internal>>
        +Create~T~(GridColumnMap~T~, gridId)$ Func~DbDataReader,T~
    }
    class SqlGridDataSource~T~ {
        -string sql
        -Func~DbDataReader,T~ read
        -MemoryCache counts and groups
    }
    class SqlGridOptions {
        +SqlDialect? Dialect
        +bool EnumsAsText
        +TimeSpan ResultCacheDuration
        +QuickSearch(string match, string? rank)
    }
    class SqlDialect {
        +PostgreSql$
        +Sqlite$
        +QuoteIdentifier(name)
        +Like(expression, pattern)
        +AppendPaging(sql, take, skip)
    }
    class IGridDataSource { <<interface>> }
    IGridDataSource <|.. SqlGridDataSource~T~
    SqlGridBuilderExtensions ..> SqlGridDataSource~T~
    SqlGridBuilderExtensions ..> SqlRowMapper : when read is null
    SqlGridDataSource~T~ --> SqlGridOptions
    SqlGridOptions --> SqlDialect
    SqlGridDataSource~T~ ..> GridColumnMap~T~ : column keys, row key
    class GridColumnMap~T~
```

Your query returns one column per grid column, named by its key. Without a `read` function, rows are built from the
column selectors when the grid is built: each value goes to the member path its selector reads, intermediate objects
are created, and positional records are bound through their constructor. A computed column or read-only member fails
at startup. Every request wraps the query as a subquery, and all values are parameters:

```sql
SELECT g.* FROM (your query) AS g
WHERE g."desk" IN (@p0, @p1) AND (your quick-search match)   -- default: g."trader" ILIKE @searchPattern OR ...
ORDER BY (your rank) DESC, g."id" ASC                         -- rank: a search the user has not sorted
LIMIT @p2 OFFSET @p3
```

Group levels use `SELECT g."col", COUNT(*), SUM(g."x") ... GROUP BY g."col"`; value lists use `SELECT DISTINCT`.
PostgreSQL and SQLite inline simple subqueries, so filters still reach the base tables' indexes. The semantics
(blanks, case-insensitive text, whole-day timestamps, exact sets) are those of the LINQ sources, and the test suite
runs the same cases against both.

## ServerGrid.AspNetCore

```mermaid
sequenceDiagram
    participant B as Browser (AG Grid SSRM)
    participant N as Next.js (rewrite /api/grids/*)
    participant E as MapServerGrids endpoints
    participant R as IGridRegistry
    participant D as GridDefinition
    participant S as IGridDataSource

    B->>N: POST /api/grids/trades/rows {GridQuery}
    N->>E: proxy
    E->>R: Find("trades")
    R-->>E: GridDefinition (built once, at startup)
    E->>E: authorize (grid's policy)
    E->>D: CreateContext(services, user) → partition
    E->>D: GetRowsAsync(query, context)
    D->>D: GridQueryNormalizer (400 on GridQueryException)
    D->>S: GetRowsAsync(normalised query, context)
    S-->>D: GridRowsResult
    D->>D: enrichers, for leaf rows (Extras)
    D-->>E: result
    E-->>B: {"rows":[...schema columns and extras only...], "rowCount": n}
```

Endpoints: `GET {prefix}`, `GET {prefix}/{id}/schema`, `POST {prefix}/{id}/rows`, `POST {prefix}/{id}/values`.
Rows are written column by column through the grid's `IGridRowAccessor`, then the row's extras, so properties that
are not schema columns never leave the server.

## ServerGrid.Blazor

```mermaid
classDiagram
    direction LR
    class ServerGrid~TItem~ {
        <<component>>
        +string? Grid
        +GridDefinition? Definition
        +RenderFragment? ChildContent
        +GridFilter? ExternalFilter
        +RenderFragment? ToolbarContent
        +float RowHeight
        +string Height
        +EventCallback~TItem~ OnRowClick
        +GridHandle? Handle
        +RenderFragment? Toolbar
        +string? QuickSearch
        +RefreshAsync(bool scrollToTop)
        +ScrollToRowAsync(int)
        +Extra~T~(TItem row, string name) T?
    }
    class IServerGrid {
        <<interface>>
        +string QuickSearchText
        +SetQuickSearchAsync(string?)
        +ClearFiltersAsync()
        +string StatusText
        +event Changed
    }
    class GridHandle
    class GridPart {
        <<abstract>>
        +IServerGrid? Grid
    }
    ServerGrid~TItem~ ..|> IServerGrid
    GridHandle ..|> IServerGrid : forwards to its grid
    GridPart <|-- GridSearch
    GridPart <|-- GridStatus
    GridPart <|-- GridClearFilters
    GridPart ..> IServerGrid : cascaded, or Grid = handle
    class GridColumn~TItem~ {
        <<component>>
        +string? Key
        +Expression? Property
        +string? Header
        +int? Width
        +bool? Pinned
        +bool? Hidden
        +bool? Sortable / Filterable
        +string? Format
        +RenderFragment~TItem~? CellTemplate
    }
    class ColumnFilterMenu {
        <<component>>
        +GridColumnSchema Column
        +GridFilter? Current
        +Func OnApply
    }
    ServerGrid~TItem~ *-- "*" GridColumn~TItem~ : overrides, page-only columns
    ServerGrid~TItem~ *-- ColumnFilterMenu
    ServerGrid~TItem~ ..> IGridRegistry : resolves Grid id
    ServerGrid~TItem~ ..> GridDefinition : GetRowsAsync / GetValuesAsync in-process
    class IGridRegistry { <<interface>> }
    class GridDefinition
```

The Blazor grid is an Interactive Server component: rows are rendered on the server and only HTML diffs reach the
browser. Columns come from the grid's schema. A `<GridColumn>` with a key overrides one of them (header, width,
pinning, visibility, format, template) and can turn its sorting or filtering off, never on; one without a key is a
page-only column, display-only, shown after the schema's (first when pinned). Auxiliary columns are not shown, and
`Link` columns render as anchors unless a `CellTemplate` is given. `ExternalFilter` is ANDed with the column filters
on every request; it is compared by `ToKey()`, so a page may build a new one on every render. For value lists the grid
leaves out the column's own filter itself and sends `IncludeOwnFilter`, so a page filter on that column still applies.
It calls the same `GridDefinition` as the HTTP endpoints, so validation, partitioning and caching are shared.

The toolbar is made of parts (`GridSearch`, `GridStatus`, `GridClearFilters`), components that work on an
`IServerGrid`. Inside the grid they receive it as a cascading value (the grid cascades itself); a page's `<Toolbar>`
replaces the default ones. Outside the grid they are given a `GridHandle` the page created and also gave the grid
(`Handle`): as with QuickGrid's `PaginationState`, the handle exists before the grid has rendered, so nothing waits
for `@ref`. The grid raises `Changed` after each render; parts outside it re-render then. Each part has its own
isolated CSS, reading the grid's custom properties with fallbacks, so it looks the same inside or outside the grid.
The search text is the grid's alone: a part sets it through `SetQuickSearchAsync`, which debounces and reports it
through `QuickSearchChanged` for a page that binds it.

## @servergrid/ag-grid

```mermaid
flowchart LR
    S["schema"] --> TC["toColumnDefs<br/><i>+ columnOverrides</i>"]
    TC --> CC["customizeColumns<br/><i>(page)</i>"]
    CC --> N["narrowToSchema"]
    N --> AG["AG Grid columnDefs"]
    AG -- "filterModel, sortModel, groups" --> M["toGridQuery"]
    EF["externalFilter<br/><i>(page)</i>"] --> Q
    M --> Q["GridQuery<br/><i>filter = external AND column filters</i>"]
    Q --> API["POST /rows, /values"]
```

The React hook builds AG Grid's column definitions from the schema, lays `columnOverrides` over them, and lets the page
rewrite the list with `customizeColumns`. `narrowToSchema` then keeps every column within the schema: a schema column
can lose sorting, filtering, grouping or aggregation but not gain them, and a column the schema lacks is display-only.
`externalFilter` is ANDed into every rows and value-list query; the hook reloads when its JSON changes.
The `ServerGrid` component is the hook plus a view: given a `grid` the page made with `useServerGrid`, it uses that
one instead, so the page can place the toolbar's parts (`GridSearch`, `GridStatus`, `GridClearFilters`, `GridTitle`;
`useGridSearch` for a box of its own) anywhere; its default toolbar (`GridToolbar`) is made of the same parts. The
search text lives in the hook (or in the page, with `quickSearch`), and a ref holds the debounced value the datasource
reads. The default styles (`serverGridCss`) are rendered in a `<style>` element with every selector in `:where()`.
 The options that
tie AG Grid to the server (row model, datasource, column definitions, row ids) belong to the hook; everything else
merges through `gridOptions`.

## Adding a grid

```csharp
public sealed class OrdersGrid : GridConfiguration<Order>
{
    public override string Id => "orders";

    protected override void Configure(GridBuilder<Order> grid) => grid
        .Title("Orders")
        .RowKey(o => o.Id)
        .Column(o => o.Id, c => c.Pinned())
        .Column(o => o.Customer, c => c.Groupable())
        .Column(o => o.Total, c => c.Format("N2").Aggregations(GridAggFunc.Sum, GridAggFunc.Avg))
        .RequireAuthorization("Sales")
        .PartitionBy((user, _) => user.FindFirst("tenant")!.Value)
        .FromDbContext<Order, ShopDb>((db, ctx) => db.Orders.Where(o => o.TenantId == ctx.Partition));
}

// Program.cs
builder.Services.AddGrid<OrdersGrid>()
    .WithMemoryCache(o => o.RefreshInterval = TimeSpan.FromMinutes(1));   // optional; one cache per tenant here
```

Then `<ServerGrid gridId="orders" />` in React, or `<ServerGrid TItem="Order" Grid="orders" />` in Blazor.
