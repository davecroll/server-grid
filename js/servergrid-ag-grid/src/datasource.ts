import type { IServerSideDatasource, IServerSideGetRowsParams } from 'ag-grid-community';
import type { ServerGridClient } from './client';
import { toGridQuery } from './mapping';
import { allOf, capabilitiesOf, limitsOf, type GridFilter, type GridQuery, type GridRowsResult, type GridSchema } from './protocol';
import { toGroupRowData } from './rows';

export interface RowsLoadedEvent {
  query: GridQuery;
  result: GridRowsResult;
  /** Row count reported to AG Grid (undefined if unknown). */
  rowCount: number | undefined;
  /** True for the top level (no group path). */
  isRoot: boolean;
}

export interface ServerSideDatasourceOptions {
  client: ServerGridClient;
  gridId: string;
  schema: GridSchema;
  /** Current quick-search text (read on every request). Ignored if the grid does not support quick search. */
  getQuickSearch?: () => string | null | undefined;
  /**
   * Filter set outside the grid, e.g. by the page's own controls (read on every request). It is ANDed with the grid's
   * column filters, so it narrows what they show, and it uses schema columns like any other filter.
   */
  getExternalFilter?: () => GridFilter | null | undefined;
  /** Called after every successful block load. */
  onRowsLoaded?: (event: RowsLoadedEvent) => void;
  /** Called when a block fails to load (not for aborted requests). */
  onError?: (error: unknown, query: GridQuery) => void;
  /** Final hook to adjust the query before it is sent. */
  transformQuery?: (query: GridQuery) => GridQuery;
}

export interface ServerGridDatasource extends IServerSideDatasource {
  /** Aborts in-flight requests and ignores any later results. AG Grid calls this when the datasource is replaced. */
  destroy(): void;
  readonly destroyed: boolean;
}

/** What makes two requests part of the same view: everything but the block range and the group path. */
function viewKey(query: GridQuery): string {
  const { filter, sort, quickSearch, groupBy, aggregates } = query;
  return JSON.stringify([filter ?? null, sort ?? [], quickSearch ?? null, groupBy ?? [], aggregates ?? []]);
}

/**
 * An AG Grid `IServerSideDatasource` that speaks the ServerGrid protocol. AG Grid gives the datasource no
 * per-request cancellation hook, so the datasource cancels for it: when a request for a new view arrives (the user
 * changed a filter, the sort or the search), requests still running for the old view are aborted and their results
 * dropped, so a slow old response never overwrites the new view's rows, count or error. Everything in flight is
 * aborted when the datasource is destroyed (or the grid is).
 */
export function createServerSideDatasource(options: ServerSideDatasourceOptions): ServerGridDatasource {
  const { client, gridId, schema } = options;
  const capabilities = capabilitiesOf(schema);
  const { maxBlockSize } = limitsOf(schema);
  const inFlight = new Map<AbortController, string>();
  let destroyed = false;

  const getRows = (params: IServerSideGetRowsParams) => {
    if (destroyed) return;
    const quickSearch = capabilities.quickSearch ? options.getQuickSearch?.() : undefined;
    let query = toGridQuery(params.request, { quickSearch, maxBlockSize });
    const external = options.getExternalFilter?.();
    if (external) query.filter = allOf([external, query.filter]);
    if (options.transformQuery) query = options.transformQuery(query);

    const key = viewKey(query);
    for (const [other, otherKey] of inFlight) {
      if (otherKey !== key) {
        other.abort();
        inFlight.delete(other);
      }
    }
    const controller = new AbortController();
    inFlight.set(controller, key);
    const gone = () => destroyed || params.api?.isDestroyed?.() === true;

    client
      .getRows(gridId, query, controller.signal)
      .then((result) => {
        if (gone()) return;
        if (controller.signal.aborted) {
          // An old view: AG Grid frees a request slot only on success or fail, so settle it, without reporting.
          params.fail();
          return;
        }
        const groupBy = query.groupBy ?? [];
        const groupKeys = query.groupKeys ?? [];
        const isGroupLevel = groupKeys.length < groupBy.length;
        const rowData = isGroupLevel
          ? (result.groups ?? []).map((g) => toGroupRowData(g, groupBy[groupKeys.length], groupKeys))
          : (result.rows ?? []);

        let rowCount = typeof result.rowCount === 'number' ? result.rowCount : undefined;
        if (rowCount === undefined && rowData.length < query.endRow - query.startRow) {
          // Unknown total but a short block: this is the last one.
          rowCount = query.startRow + rowData.length;
        }
        params.success({ rowData, rowCount });
        options.onRowsLoaded?.({ query, result, rowCount, isRoot: groupKeys.length === 0 });
      })
      .catch((error: unknown) => {
        if (gone()) return;
        params.fail();
        if (!controller.signal.aborted) options.onError?.(error, query);
      })
      .finally(() => inFlight.delete(controller));
  };

  return {
    getRows,
    destroy() {
      destroyed = true;
      for (const controller of inFlight.keys()) controller.abort();
      inFlight.clear();
    },
    get destroyed() {
      return destroyed;
    },
  };
}
