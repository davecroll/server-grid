# ServerGrid wire protocol (v1)

The protocol is owned by `ServerGrid.Abstractions` (C# types in parentheses). Front ends translate their own
models (AG Grid `IServerSideGetRowsRequest`, the Blazor grid's menus) into it; data sources never see a UI library's
JSON. All names are camelCase. Protocol enums are camelCase strings.

Base path in the sample: `/api/grids`.

| Method | Path | Body | Response |
|---|---|---|---|
| GET  | `/api/grids` | – | `[{ "id": "trades", "title": "Trades" }]` |
| GET  | `/api/grids/{gridId}/schema` | – | `GridSchema` |
| POST | `/api/grids/{gridId}/rows` | `GridQuery` | `GridRowsResult` |
| POST | `/api/grids/{gridId}/values` | `GridValuesQuery` | `GridValuesResult` |

Errors: `400` with `application/problem+json` (`{ "title", "detail", "status" }`) for invalid queries (unknown
column, operator not allowed, bad value, limits) and malformed JSON (including `null` where a value is required);
`415` for a body that is not JSON; `404` unknown grid; `401/403` per the grid's policy.

## GridSchema (`GridSchema`, `GridColumn`, `GridCapabilities`, `GridLimits`)

```json
{
  "id": "trades",
  "title": "Trades",
  "rowKey": "id",
  "capabilities": { "grouping": true, "aggregation": true, "valueLists": true, "quickSearch": true },
  "limits": {
    "maxBlockSize": 1000, "maxValues": 5000, "maxGroupDepth": 6,
    "maxFilterNodes": 200, "maxSetValues": 10000, "maxQuickSearchLength": 200
  },
  "columns": [
    {
      "key": "notional", "header": "Notional", "dataType": "number", "nullable": false,
      "sortable": true, "filterable": true, "groupable": false, "searchable": false,
      "aggFuncs": ["sum", "avg", "min", "max"], "format": "N2", "width": 150, "hidden": false
    },
    { "key": "side", "header": "Side", "dataType": "enum", "enumValues": ["Buy", "Sell"], "groupable": true, "...": "..." },
    { "key": "id", "header": "Trade #", "dataType": "number", "pinned": "left", "format": "D", "...": "..." },
    { "key": "trader", "header": "Trader", "dataType": "text", "link": "/traders/{traderId}", "...": "..." },
    { "key": "traderId", "header": "traderId", "dataType": "number", "auxiliary": true, "hidden": true, "sortable": false, "filterable": false }
  ],
  "extras": ["actions"]
}
```

* `dataType`: `text | number | date | dateTime | boolean | enum | other`.
* `aggFuncs`: subset of `sum | avg | min | max | count`.
* `pinned`: `left | right` (omitted when not pinned). Properties that are null are omitted.
* `link`: the cells are links. A URL template whose `{columnKey}` placeholders are replaced with that row's values,
  URL-encoded. When a placeholder's value is null the cell is plain text; group rows are never linked.
* `auxiliary`: the value is carried in every row (typically the id behind a link) but is not a column. Front ends do
  not show it; it is never sortable, filterable, groupable or searchable.
* `extras`: values the server computes for each leaf row after reading it (`Enrich`), e.g. the actions a workflow
  item allows. Each leaf row carries them under these names, beside its columns, as any JSON value. They are not
  columns: never sortable, filterable, groupable or searchable; group rows have none. Omitted or `[]` when there are none.
* `format` (.NET notation, both front ends implement this subset): `N<d>` grouped number with d decimals, `F<d>`
  fixed decimals, `P<d>` percent (value 0.25 → 25%), `D` plain integer, otherwise a date pattern using the tokens
  `yyyy MM dd HH mm ss` (other characters literal).

## Cell values in rows

| dataType | JSON |
|---|---|
| text | string or null |
| number | number or null |
| date | `"2024-03-01"` |
| dateTime | `"2024-03-01T14:05:00"` (no offset = server local/unspecified; `Z` when UTC) |
| boolean | `true`/`false` |
| enum | declared name, e.g. `"Buy"` |

The same encodings are used for filter values, set values and group keys in requests. Filter values may also be
sent as strings; the server converts them to the column type. For `dateTime` columns a date-only value
(`"2024-03-01"`) in a *condition* means the whole day (`equalTo` = that day, `lessThan` = before that day,
`greaterThan` = after that day, `between` = both days inclusive).

## GridQuery (`GridQuery`)

```json
{
  "startRow": 0,
  "endRow": 100,
  "filter": { "type": "and", "filters": [
    { "type": "condition", "column": "trader", "operator": "contains", "value": "smith" },
    { "type": "condition", "column": "notional", "operator": "between", "value": 1000, "value2": 5000 },
    { "type": "set", "column": "desk", "values": ["FX", "Rates", null] }
  ]},
  "quickSearch": "apple",
  "sort": [{ "column": "tradeDate", "direction": "desc" }],
  "groupBy": ["region", "desk"],
  "groupKeys": ["EMEA"],
  "aggregates": [{ "column": "notional", "func": "sum" }]
}
```

* `endRow` is exclusive. A block holds at most `limits.maxBlockSize` rows (default 1000, set per grid); a larger one
  is rejected (400) rather than cut short, because a short block reads as the last one. Both front ends size their
  blocks from the schema.
* **Quick search.** By default `quickSearch` finds rows where any searchable column (`searchable: true` in the
  schema) contains the text, case-insensitive. A grid may define its own search instead (the sample finds trader
  names by trigram similarity); then no column is marked. `capabilities.quickSearch` says whether to offer the box.
  When the grid ranks matches and there is no `sort`, leaf rows come best match first.
* Omitted fields default to empty/null. `select` (array of column keys) is an optional projection hint.
* **Grouping.** `groupBy` lists the group columns from the top; `groupKeys` is the path of keys of the level being
  requested. If `groupKeys.length < groupBy.length` the response contains **group rows** for column
  `groupBy[groupKeys.length]` within that path; otherwise it contains **leaf rows** inside that path.
  A `null` key is the "blank" group (null or empty string).
* **Sorting at group level.** A sort entry on the current group column orders groups by key; a sort entry on an
  aggregated column orders groups by that aggregate; other entries are ignored. Default: key ascending.
  Leaf rows always get the row key as a final tie-breaker so paging is stable.

### Filters (`GridFilter`)

| type | fields | meaning |
|---|---|---|
| `and` | `filters: GridFilter[]` | all must match |
| `or` | `filters: GridFilter[]` | any must match |
| `condition` | `column, operator, value?, value2?` | one comparison |
| `set` | `column, values[], exclude?` | value is (not, if `exclude`) in `values`; `null` = blanks. Exact match. |

`operator`: `contains | notContains | equalTo | notEqualTo | startsWith | endsWith | greaterThan |
greaterThanOrEqual | lessThan | lessThanOrEqual | between | isEmpty | isNotEmpty`.
Text comparisons are case-insensitive. `between` is inclusive on both ends. `isEmpty` matches null or `""`.
Allowed operators per type: text → contains, notContains, equalTo, notEqualTo, startsWith, endsWith, isEmpty,
isNotEmpty; number/date/dateTime → equalTo, notEqualTo, greaterThan, greaterThanOrEqual, lessThan,
lessThanOrEqual, between (+ isEmpty/isNotEmpty if nullable); enum/boolean → equalTo, notEqualTo (+ blanks if nullable).

## GridRowsResult

Leaf level:

```json
{ "rows": [ { "id": 100001, "tradeDate": "2024-03-01", "side": "Buy", "notional": 12345.5 } ], "rowCount": 81234 }
```

Group level:

```json
{ "groups": [ { "key": "FX", "childCount": 10234, "aggregates": { "notional": 123456789.12 } } ], "rowCount": 10 }
```

`rowCount` is the total at this level (rows or groups) for the current filter, or omitted if unknown.
Rows contain exactly the schema's columns, keyed by column key.

## GridValuesQuery / GridValuesResult

```json
{ "column": "desk", "filter": { "...": "current filter" }, "quickSearch": null, "search": null, "limit": 1000 }
```

The server ignores conditions on `column` itself (Excel behaviour: a value list shows what the *other* filters
leave), unless `"includeOwnFilter": true`. `search` narrows to values whose formatted text contains it.

```json
{ "values": ["Credit", "EM", "FX"], "hasBlanks": true, "truncated": false }
```

`values` are sorted and never contain blanks; `hasBlanks` says whether a "(Blanks)" entry applies.

## Sample grids

The sample API registers the same trades grid twice, with identical schemas:

| id | source |
|---|---|
| `trades` | EF Core over Postgres |
| `trades-sql` | raw SQL over Postgres through ADO.NET (ServerGrid.Sql) |

`Grids:MemoryCache` in the API's `appsettings.json` holds both in memory (on by default). Quick search always runs in
Postgres and finds trader names by trigram similarity, typos allowed. With no `sort`, it returns the closest names
first.

Trade columns: `id` (number, row key, pinned left, `D`), `tradeDate` (date), `bookedAt` (dateTime,
`yyyy-MM-dd HH:mm`), `trader` (link `/traders/{traderId}`), `desk`, `region`, `counterparty`, `ticker`, `instrument`,
`currency` (text), `side` (enum Buy/Sell), `status` (enum New/Pending/Confirmed/Settled/Cancelled/Failed), `quantity`
(number `N0`), `price` (number `N2`), `notional` (number `N2`), `isSettled` (boolean), `commission` (number, nullable,
`N2`), `notes` (text, nullable), and the auxiliary `traderId`. Groupable: trader, desk, region,
counterparty, ticker, currency, side, status, isSettled, tradeDate. Aggregatable: quantity, notional, commission
(sum/avg/min/max), price (avg/min/max).

The sample also serves `GET /api/traders/{id}` (one trader with activity totals) for its trader pages; it is not part
of the grid protocol.
