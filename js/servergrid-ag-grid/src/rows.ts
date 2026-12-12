import type { GetRowIdFunc } from 'ag-grid-community';
import type { GridGroupRow, GridSchema, GridValue } from './protocol';

/** Field on group row data holding the server's `childCount` (wire it to AG Grid's `getChildCount`). */
export const GROUP_CHILD_COUNT_FIELD = '__sgChildCount';
/** Field on group row data holding the full key path of the group (used for row ids). */
export const GROUP_PATH_FIELD = '__sgGroupPath';

/** Row data the datasource hands to AG Grid for a group row. */
export interface ServerGridGroupData {
  [GROUP_CHILD_COUNT_FIELD]: number;
  [GROUP_PATH_FIELD]: GridValue[];
  [column: string]: unknown;
}

/** Converts a protocol group row into AG Grid row data: `{ [groupColumn]: key, ...aggregates, __sgChildCount, __sgGroupPath }`. */
export function toGroupRowData(group: GridGroupRow, groupColumn: string, parentKeys: readonly GridValue[]): ServerGridGroupData {
  return {
    ...(group.aggregates ?? {}),
    [groupColumn]: group.key,
    [GROUP_CHILD_COUNT_FIELD]: group.childCount,
    [GROUP_PATH_FIELD]: [...parentKeys, group.key],
  };
}

export function isGroupRowData(data: unknown): data is ServerGridGroupData {
  return !!data && typeof data === 'object' && Array.isArray((data as Record<string, unknown>)[GROUP_PATH_FIELD]);
}

/** Child count of a group row produced by the datasource (for AG Grid's `getChildCount`). */
export function getGroupChildCount(data: unknown): number | undefined {
  if (!isGroupRowData(data)) return undefined;
  const count = data[GROUP_CHILD_COUNT_FIELD];
  return typeof count === 'number' ? count : undefined;
}

/**
 * Stable id of a row produced by the datasource: leaf rows → `String(data[schema.rowKey])`, group rows → JSON of the
 * group path. Returns undefined when the schema has no row key and the row is a leaf.
 */
export function getRowId(data: unknown, schema: Pick<GridSchema, 'rowKey'>): string | undefined {
  if (isGroupRowData(data)) return JSON.stringify(data[GROUP_PATH_FIELD]);
  if (!schema.rowKey || !data || typeof data !== 'object') return undefined;
  const key = (data as Record<string, unknown>)[schema.rowKey];
  return key === undefined || key === null ? undefined : String(key);
}

/**
 * AG Grid `getRowId` callback for a schema, or undefined when the schema has no `rowKey` (AG Grid then assigns ids).
 */
export function createGetRowId<TData = any>(schema: Pick<GridSchema, 'rowKey'>): GetRowIdFunc<TData> | undefined {
  if (!schema.rowKey) return undefined;
  return (params) => getRowId(params.data, schema) ?? `__sg_${params.level}_${JSON.stringify(params.parentKeys ?? [])}`;
}
