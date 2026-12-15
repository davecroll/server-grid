import type { GridOptions } from 'ag-grid-community';
import type { GridLimits } from '../protocol';

/** AG Grid options the hook owns: the server decides the rows, the columns and the row ids. */
export type ServerGridOwnedOption = 'rowModelType' | 'serverSideDatasource' | 'columnDefs' | 'getRowId' | 'getChildCount';

/** AG Grid options for a ServerGrid: any option but the ones the hook owns. Customise columns with `columnOverrides` or `customizeColumns`. */
export type ServerGridOptions = Omit<GridOptions, ServerGridOwnedOption>;

const OWNED = new Set<string>(['rowModelType', 'serverSideDatasource', 'columnDefs', 'getRowId', 'getChildCount']);
const MERGED_OBJECTS = new Set<string>(['defaultColDef', 'autoGroupColumnDef']);
const warned = new Set<string>();

const isPlainObject = (value: unknown): value is Record<string, unknown> =>
  typeof value === 'object' && value !== null && !Array.isArray(value);

/**
 * The hook's AG Grid options with the app's laid over them:
 * - event handlers (`onGridReady`, `onFilterChanged`, ...) run after the hook's own instead of replacing them;
 * - `defaultColDef` and `autoGroupColumnDef` are merged property by property;
 * - the options the hook owns are ignored, with a console warning;
 * - `cacheBlockSize` is capped at the grid's `maxBlockSize`, since the server rejects larger blocks.
 */
export function mergeGridOptions(
  ours: GridOptions,
  theirs: ServerGridOptions | undefined,
  limits: Pick<GridLimits, 'maxBlockSize'>,
): GridOptions {
  const merged: Record<string, unknown> = { ...ours };
  const own = ours as Record<string, unknown>;
  for (const [key, value] of Object.entries(theirs ?? {})) {
    if (value === undefined) continue;
    if (OWNED.has(key)) {
      if (!warned.has(key)) {
        warned.add(key);
        const hint = key === 'columnDefs' ? ' Customise columns with columnOverrides or customizeColumns.' : '';
        console.warn(`[servergrid] gridOptions.${key} is ignored: the grid sets it from the server.${hint}`);
      }
      continue;
    }
    const base = own[key];
    if (/^on[A-Z]/.test(key) && typeof base === 'function' && typeof value === 'function') {
      merged[key] = (...args: unknown[]) => {
        base(...args);
        value(...args);
      };
    } else if (MERGED_OBJECTS.has(key) && isPlainObject(base) && isPlainObject(value)) {
      merged[key] = { ...base, ...value };
    } else {
      merged[key] = value;
    }
  }
  const blockSize = typeof merged.cacheBlockSize === 'number' ? merged.cacheBlockSize : 100;
  merged.cacheBlockSize = Math.min(blockSize, limits.maxBlockSize);
  return merged as GridOptions;
}
