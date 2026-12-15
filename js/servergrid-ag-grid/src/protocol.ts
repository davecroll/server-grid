/**
 * ServerGrid wire protocol (v1) types. Mirrors docs/PROTOCOL.md and src/ServerGrid.Abstractions (owned by .NET).
 * All names are camelCase; protocol enums are camelCase strings.
 */

export type GridDataType = 'text' | 'number' | 'date' | 'dateTime' | 'boolean' | 'enum' | 'other';

export type GridAggFunc = 'sum' | 'avg' | 'min' | 'max' | 'count';

export type SortDirection = 'asc' | 'desc';

export type GridPinned = 'left' | 'right';

export type FilterOperator =
  | 'contains'
  | 'notContains'
  | 'equalTo'
  | 'notEqualTo'
  | 'startsWith'
  | 'endsWith'
  | 'greaterThan'
  | 'greaterThanOrEqual'
  | 'lessThan'
  | 'lessThanOrEqual'
  | 'between'
  | 'isEmpty'
  | 'isNotEmpty';

export const GRID_AGG_FUNCS: readonly GridAggFunc[] = ['sum', 'avg', 'min', 'max', 'count'];

/** A cell value, filter operand, set value or group key in wire encoding (dates are ISO strings, enums are names). */
export type GridValue = string | number | boolean | null;

/** `GET {base}` list entry. */
export interface GridInfo {
  id: string;
  title?: string;
}

export interface GridCapabilities {
  grouping: boolean;
  aggregation: boolean;
  valueLists: boolean;
  quickSearch: boolean;
}

export interface GridColumn {
  key: string;
  header?: string;
  dataType: GridDataType;
  nullable?: boolean;
  sortable?: boolean;
  filterable?: boolean;
  groupable?: boolean;
  /** Searched by the default quick search (text columns). */
  searchable?: boolean;
  aggFuncs?: GridAggFunc[];
  enumValues?: string[];
  /** .NET-style format: N<d>, F<d>, P<d>, D, or a date pattern using yyyy MM dd HH mm ss. */
  format?: string;
  width?: number;
  hidden?: boolean;
  pinned?: GridPinned;
  /** Cells are links: a URL template whose `{columnKey}` placeholders are filled from the row, e.g. `/traders/{traderId}`. */
  link?: string;
  /** A value carried in rows (e.g. the id behind a link) that is not shown as a column. */
  auxiliary?: boolean;
}

export interface GridSchema {
  id: string;
  title?: string;
  /** Key of the column holding the unique row id. */
  rowKey: string;
  columns: GridColumn[];
  capabilities?: GridCapabilities;
  /** The most a request may ask for. Use `limitsOf(schema)` for the values with defaults filled in. */
  limits?: GridLimits;
  /**
   * Values the server computes for each leaf row (`Enrich`), carried in the row under these names beside its columns,
   * e.g. `data.actions`. Not columns: never sorted, filtered, grouped or searched; group rows have none.
   */
  extras?: string[];
}

/** A grid's request limits (`GridLimits` on the server). A larger block is rejected; a longer value list is cut short. */
export interface GridLimits {
  maxBlockSize: number;
  maxValues: number;
  maxGroupDepth: number;
  maxFilterNodes: number;
  maxSetValues: number;
  maxQuickSearchLength: number;
}

export interface GridSort {
  column: string;
  direction: SortDirection;
}

export interface GridAggregate {
  column: string;
  func: GridAggFunc;
}

export interface GridAndFilter {
  type: 'and';
  filters: GridFilter[];
}

export interface GridOrFilter {
  type: 'or';
  filters: GridFilter[];
}

export interface GridConditionFilter {
  type: 'condition';
  column: string;
  operator: FilterOperator;
  value?: GridValue;
  value2?: GridValue;
}

export interface GridSetFilter {
  type: 'set';
  column: string;
  /** `null` means blanks (null or empty string). Exact match. */
  values: GridValue[];
  exclude?: boolean;
}

export type GridFilter = GridAndFilter | GridOrFilter | GridConditionFilter | GridSetFilter;

export interface GridQuery {
  startRow: number;
  /** Exclusive. */
  endRow: number;
  filter?: GridFilter;
  quickSearch?: string;
  sort?: GridSort[];
  groupBy?: string[];
  groupKeys?: GridValue[];
  aggregates?: GridAggregate[];
  /** Optional projection hint. */
  select?: string[];
}

export interface GridGroupRow {
  key: GridValue;
  childCount: number;
  aggregates?: Record<string, GridValue>;
}

export interface GridRowsResult {
  /** Leaf level. */
  rows?: Record<string, unknown>[];
  /** Group level. */
  groups?: GridGroupRow[];
  /** Total rows/groups at this level, or omitted when unknown. */
  rowCount?: number;
}

export interface GridValuesQuery {
  column: string;
  filter?: GridFilter;
  includeOwnFilter?: boolean;
  quickSearch?: string | null;
  search?: string | null;
  limit?: number;
}

export interface GridValuesResult {
  values: GridValue[];
  hasBlanks: boolean;
  truncated: boolean;
}

export const DEFAULT_CAPABILITIES: GridCapabilities = {
  grouping: true,
  aggregation: true,
  valueLists: true,
  quickSearch: true,
};

/** The server's default limits. */
export const DEFAULT_LIMITS: GridLimits = {
  maxBlockSize: 1000,
  maxValues: 5000,
  maxGroupDepth: 6,
  maxFilterNodes: 200,
  maxSetValues: 10_000,
  maxQuickSearchLength: 200,
};

/** The schema's limits with the server defaults filled in. */
export function limitsOf(schema: GridSchema): GridLimits {
  return { ...DEFAULT_LIMITS, ...(schema.limits ?? {}) };
}

/** The schema's capabilities with protocol defaults (all true) filled in. */
export function capabilitiesOf(schema: GridSchema): GridCapabilities {
  return { ...DEFAULT_CAPABILITIES, ...(schema.capabilities ?? {}) };
}

/** AND of the non-null filters (flattening nested ANDs); undefined when none, the filter itself when one. */
export function allOf(filters: readonly (GridFilter | null | undefined)[]): GridFilter | undefined {
  return combine('and', filters);
}

/** OR of the non-null filters (flattening nested ORs); undefined when none, the filter itself when one. */
export function anyOf(filters: readonly (GridFilter | null | undefined)[]): GridFilter | undefined {
  return combine('or', filters);
}

function combine(type: 'and' | 'or', filters: readonly (GridFilter | null | undefined)[]): GridFilter | undefined {
  const list: GridFilter[] = [];
  for (const f of filters) {
    if (f == null) continue;
    if (f.type === type) list.push(...f.filters);
    else list.push(f);
  }
  if (list.length === 0) return undefined;
  if (list.length === 1) return list[0];
  return { type, filters: list } as GridFilter;
}
