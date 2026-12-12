import type { IServerSideDatasource, IServerSideGetRowsParams } from 'ag-grid-community';
import type { ServerGridClient } from './client';
import { toGridQuery } from './mapping';
import { capabilitiesOf, type GridQuery, type GridRowsResult, type GridSchema } from './protocol';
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

/**
 * An AG Grid `IServerSideDatasource` that speaks the ServerGrid protocol. AG Grid gives the datasource no
 * per-request cancellation hook, so in-flight requests are aborted when the datasource is destroyed (or the grid
 * is), and results arriving after that are dropped.
 */
export function createServerSideDatasource(options: ServerSideDatasourceOptions): ServerGridDatasource {
  const { client, gridId, schema } = options;
  const capabilities = capabilitiesOf(schema);
  const inFlight = new Set<AbortController>();
  let destroyed = false;

  const getRows = (params: IServerSideGetRowsParams) => {
    if (destroyed) return;
    const quickSearch = capabilities.quickSearch ? options.getQuickSearch?.() : undefined;
    let query = toGridQuery(params.request, { quickSearch });
    if (options.transformQuery) query = options.transformQuery(query);

    const controller = new AbortController();
    inFlight.add(controller);
    const isStale = () => destroyed || controller.signal.aborted || params.api?.isDestroyed?.() === true;

    client
      .getRows(gridId, query, controller.signal)
      .then((result) => {
        if (isStale()) return;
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
        if (isStale()) return;
        params.fail();
        options.onError?.(error, query);
      })
      .finally(() => inFlight.delete(controller));
  };

  return {
    getRows,
    destroy() {
      destroyed = true;
      for (const controller of inFlight) controller.abort();
      inFlight.clear();
    },
    get destroyed() {
      return destroyed;
    },
  };
}
