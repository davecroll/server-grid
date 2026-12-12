import type { ColumnVO, IServerSideGetRowsRequest, SortModelItem } from 'ag-grid-community';
import {
  allOf,
  anyOf,
  DEFAULT_LIMITS,
  GRID_AGG_FUNCS,
  type FilterOperator,
  type GridAggFunc,
  type GridAggregate,
  type GridFilter,
  type GridQuery,
  type GridSort,
  type GridValue,
} from './protocol';

/** Column id AG Grid gives the auto group column (`groupDisplayType: 'singleColumn'`); multi-column mode appends `-<colId>`. */
export const AUTO_GROUP_COLUMN_ID = 'ag-Grid-AutoColumn';

export interface ToGridQueryOptions {
  /** Free-text quick search; blank values are omitted. */
  quickSearch?: string | null;
  /** Optional projection hint passed through as `select`. */
  select?: string[];
  /** Rows asked for when AG Grid asks for "all rows" (no endRow): the grid's `limits.maxBlockSize`. Default 1000. */
  maxBlockSize?: number;
}

/** The subset of `IServerSideGetRowsRequest` the mapping reads (pivot fields are ignored). */
export type ServerSideRowsRequest = Pick<
  IServerSideGetRowsRequest,
  'startRow' | 'endRow' | 'rowGroupCols' | 'valueCols' | 'groupKeys' | 'sortModel'
> & { filterModel?: unknown };

/**
 * Translates an AG Grid Server-Side Row Model request into a ServerGrid `GridQuery`.
 * Empty collections and blank values are omitted (the server defaults them).
 */
export function toGridQuery(request: ServerSideRowsRequest, options: ToGridQueryOptions = {}): GridQuery {
  const startRow = request.startRow ?? 0;
  const endRow = request.endRow ?? startRow + (options.maxBlockSize ?? DEFAULT_LIMITS.maxBlockSize);
  const groupCols = request.rowGroupCols ?? [];
  const groupBy = groupCols.map(columnKeyOf);
  const groupKeys = (request.groupKeys ?? []).map(toGroupKey);
  const aggregates = toAggregates(request.valueCols ?? []);
  const sort = toSort(request.sortModel ?? [], groupCols);
  const filter = toGridFilter(request.filterModel);
  const quickSearch = options.quickSearch?.trim();

  const query: GridQuery = { startRow, endRow };
  if (filter) query.filter = filter;
  if (quickSearch) query.quickSearch = quickSearch;
  if (sort.length) query.sort = sort;
  if (groupBy.length) query.groupBy = groupBy;
  if (groupKeys.length) query.groupKeys = groupKeys;
  if (aggregates.length) query.aggregates = aggregates;
  if (options.select?.length) query.select = [...options.select];
  return query;
}

function columnKeyOf(col: ColumnVO): string {
  return col.field ?? col.id;
}

function toGroupKey(key: unknown): GridValue {
  if (key === undefined || key === null || key === '') return null;
  if (typeof key === 'string' || typeof key === 'number' || typeof key === 'boolean') return key;
  return String(key);
}

function toAggregates(valueCols: readonly ColumnVO[]): GridAggregate[] {
  const result: GridAggregate[] = [];
  for (const col of valueCols) {
    const func = col.aggFunc as GridAggFunc | undefined;
    if (func && GRID_AGG_FUNCS.includes(func)) result.push({ column: columnKeyOf(col), func });
  }
  return result;
}

function toSort(sortModel: readonly SortModelItem[], groupCols: readonly ColumnVO[]): GridSort[] {
  const result: GridSort[] = [];
  const seen = new Set<string>();
  const add = (column: string, direction: GridSort['direction']) => {
    if (seen.has(column)) return;
    seen.add(column);
    result.push({ column, direction });
  };

  for (const item of sortModel) {
    if (item.sort !== 'asc' && item.sort !== 'desc') continue;
    if (item.colId.startsWith(AUTO_GROUP_COLUMN_ID)) {
      // 'ag-Grid-AutoColumn' (single group column) sorts every group level; 'ag-Grid-AutoColumn-<colId>'
      // (one group column per level) sorts that level only.
      const suffix = item.colId.slice(AUTO_GROUP_COLUMN_ID.length).replace(/^-/, '');
      const match = suffix ? groupCols.find((c) => c.id === suffix || c.field === suffix) : undefined;
      for (const col of match ? [match] : groupCols) add(columnKeyOf(col), item.sort);
      continue;
    }
    add(item.colId, item.sort);
  }
  return result;
}

// ---------------------------------------------------------------------------------------------------------------
// Filters

const OPERATORS: Record<string, FilterOperator> = {
  equals: 'equalTo',
  notEqual: 'notEqualTo',
  contains: 'contains',
  notContains: 'notContains',
  startsWith: 'startsWith',
  endsWith: 'endsWith',
  lessThan: 'lessThan',
  lessThanOrEqual: 'lessThanOrEqual',
  greaterThan: 'greaterThan',
  greaterThanOrEqual: 'greaterThanOrEqual',
  inRange: 'between',
  blank: 'isEmpty',
  notBlank: 'isNotEmpty',
};

const NO_OPERAND = new Set<FilterOperator>(['isEmpty', 'isNotEmpty']);

type AnyModel = Record<string, any>;

/**
 * Translates an AG Grid filter model (keyed by column id) into a ServerGrid filter: the AND of every column's
 * filter. Returns undefined when nothing is filtered. Unsupported models (custom filters, date presets, the
 * Advanced Filter) are dropped.
 */
export function toGridFilter(filterModel: unknown): GridFilter | undefined {
  if (!filterModel || typeof filterModel !== 'object') return undefined;
  const model = filterModel as AnyModel;
  // An Advanced Filter model is a single expression with a top-level filterType (not keyed by column): unsupported.
  if (typeof model.filterType === 'string') return undefined;
  return allOf(Object.entries(model).map(([column, m]) => toColumnFilter(column, m)));
}

/** Translates one column's filter model (simple, combined, set or multi). */
export function toColumnFilter(column: string, model: unknown): GridFilter | undefined {
  if (!model || typeof model !== 'object') return undefined;
  const m = model as AnyModel;

  if (m.filterType === 'multi') {
    const subModels: unknown[] = Array.isArray(m.filterModels) ? m.filterModels : [];
    return allOf(subModels.map((sub) => toColumnFilter(column, sub)));
  }

  if (m.filterType === 'set') {
    const values: unknown[] = Array.isArray(m.values) ? m.values : [];
    return { type: 'set', column, values: values.map(toSetValue) };
  }

  if (Array.isArray(m.conditions) && (m.operator === 'AND' || m.operator === 'OR')) {
    const parts = (m.conditions as unknown[]).map((c) => toCondition(column, c as AnyModel, m.filterType));
    return m.operator === 'OR' ? anyOf(parts) : allOf(parts);
  }

  return toCondition(column, m, m.filterType);
}

function toSetValue(value: unknown): GridValue {
  if (value === undefined || value === null) return null;
  if (typeof value === 'string' || typeof value === 'number' || typeof value === 'boolean') return value;
  return String(value);
}

function toCondition(column: string, model: AnyModel | null | undefined, parentFilterType?: string): GridFilter | undefined {
  if (!model || typeof model !== 'object') return undefined;
  const operator = OPERATORS[model.type as string];
  if (!operator) return undefined;
  if (NO_OPERAND.has(operator)) return { type: 'condition', column, operator };

  const filterType = (model.filterType as string | undefined) ?? parentFilterType;
  const isDate = filterType === 'date' || filterType === 'dateString' || filterType === 'dateTime';
  const value = isDate ? toDateOperand(model.dateFrom) : toOperand(model.filter);
  if (value === undefined) return undefined;

  if (operator === 'between') {
    const value2 = isDate ? toDateOperand(model.dateTo) : toOperand(model.filterTo);
    if (value2 === undefined) return undefined;
    return { type: 'condition', column, operator, value, value2 };
  }
  return { type: 'condition', column, operator, value };
}

function toOperand(value: unknown): GridValue | undefined {
  if (value === undefined || value === null || value === '') return undefined;
  if (typeof value === 'number') return Number.isFinite(value) ? value : undefined;
  if (typeof value === 'string' || typeof value === 'boolean') return value;
  return String(value);
}

/** AG Grid date filter values are 'YYYY-MM-DD hh:mm:ss' (or with a 'T'); the protocol wants 'YYYY-MM-DD'. */
export function toDateOperand(value: unknown): string | undefined {
  if (typeof value !== 'string' || value.trim() === '') return undefined;
  const match = /^(\d{4}-\d{2}-\d{2})/.exec(value.trim());
  return match ? match[1] : value.trim();
}
