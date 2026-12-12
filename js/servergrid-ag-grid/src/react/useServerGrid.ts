'use client';

import type {
  ColDef,
  FilterChangedEvent,
  GridApi,
  GridOptions,
  GridReadyEvent,
  SideBarDef,
  Theme,
} from 'ag-grid-community';
import { themeQuartz } from 'ag-grid-community';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { createServerGridClient, type ServerGridClient, type ServerGridClientOptions } from '../client';
import { toColumnDefs } from '../columns';
import { createServerSideDatasource } from '../datasource';
import { capabilitiesOf, type GridQuery, type GridSchema } from '../protocol';
import { createGetRowId, getGroupChildCount } from '../rows';

/** The most rows the server returns in one block (`GridLimits.MaxBlockSize`). */
const MAX_BLOCK_SIZE = 1000;

export interface UseServerGridOptions {
  gridId: string;
  /** Base URL of the grids API. Default `/api/grids` (same origin; proxy it to the ASP.NET API). */
  baseUrl?: string;
  /** Schema fetched on the server (e.g. in a React Server Component) to save a round trip. Used when its id matches. */
  initialSchema?: GridSchema | null;
  /** Per-column ColDef overrides merged last. Pass a stable reference (module constant or useMemo). */
  columnOverrides?: Record<string, Partial<ColDef>>;
  fetch?: typeof fetch;
  headers?: ServerGridClientOptions['headers'];
  /** Quick-search debounce. Default 300 ms. */
  quickSearchDebounceMs?: number;
  /** AG Grid theme. Default `themeQuartz`. */
  theme?: Theme | 'legacy';
  /** Rows per request (AG Grid's cache block size). Default 100; at most 1000, the server's limit. */
  cacheBlockSize?: number;
  /** Blocks kept per cache before purging. Default 20. */
  maxBlocksInCache?: number;
  /**
   * Called when the schema, a block of rows or a set filter's value list fails to load. `query` is set for row
   * blocks, `column` for value lists.
   */
  onError?: (error: unknown, context?: { query?: GridQuery; column?: string }) => void;
}

/** The props `useServerGrid` builds for `<AgGridReact {...gridProps} />`. */
export type ServerGridAgGridProps = GridOptions & { theme: Theme | 'legacy' };

export interface UseServerGridResult {
  schema: GridSchema | null;
  /** Schema load error, or the last row-load error (cleared by the next successful load). */
  error: unknown;
  /** True while the schema is loading. */
  loading: boolean;
  gridProps: ServerGridAgGridProps;
  /** Current quick-search input text (applied after the debounce). */
  quickSearch: string;
  setQuickSearch: (value: string) => void;
  api: GridApi | null;
  client: ServerGridClient;
  /** Top-level row (or group) count from the last load, if known. */
  rowCount: number | undefined;
  /** True when any column filter is active. */
  filterActive: boolean;
  /** Clears column filters and quick search. */
  clearFilters: () => void;
  /** Purges the server-side cache and reloads. */
  refresh: () => void;
}

const DEFAULT_COL_DEF: ColDef = { minWidth: 80, resizable: true };

export function useServerGrid(options: UseServerGridOptions): UseServerGridResult {
  const {
    gridId,
    baseUrl = '/api/grids',
    initialSchema,
    columnOverrides,
    quickSearchDebounceMs = 300,
    theme = themeQuartz,
    cacheBlockSize = 100,
    maxBlocksInCache = 20,
  } = options;

  // Latest callbacks/headers without recreating the client or datasource.
  const latest = useRef(options);
  latest.current = options;

  const client = useMemo(
    () =>
      createServerGridClient({
        baseUrl,
        fetch: (input, init) => (latest.current.fetch ?? globalThis.fetch)(input, init),
        headers: async () => {
          const h = latest.current.headers;
          return (typeof h === 'function' ? await h() : h) ?? {};
        },
      }),
    [baseUrl],
  );

  const matchingInitial = initialSchema && initialSchema.id === gridId ? initialSchema : null;
  const [schemaState, setSchemaState] = useState<{ gridId: string; schema: GridSchema | null; error: unknown }>(() => ({
    gridId,
    schema: matchingInitial,
    error: undefined,
  }));

  useEffect(() => {
    if (matchingInitial) {
      setSchemaState((s) => (s.schema === matchingInitial ? s : { gridId, schema: matchingInitial, error: undefined }));
      return;
    }
    const controller = new AbortController();
    setSchemaState({ gridId, schema: null, error: undefined });
    client.getSchema(gridId, controller.signal).then(
      (schema) => {
        if (!controller.signal.aborted) setSchemaState({ gridId, schema, error: undefined });
      },
      (error: unknown) => {
        if (controller.signal.aborted) return;
        setSchemaState({ gridId, schema: null, error });
        latest.current.onError?.(error, {});
      },
    );
    return () => controller.abort();
  }, [client, gridId, matchingInitial]);

  const schema = schemaState.gridId === gridId ? schemaState.schema : matchingInitial;

  // Quick search: the input value is state; the applied value lives in a ref the datasource reads per request.
  const [quickSearch, setQuickSearch] = useState('');
  const appliedQuickSearch = useRef('');
  const [api, setApi] = useState<GridApi | null>(null);
  const apiRef = useRef<GridApi | null>(null);

  useEffect(() => {
    const next = quickSearch.trim();
    if (next === appliedQuickSearch.current) return;
    const timer = setTimeout(() => {
      appliedQuickSearch.current = next;
      const gridApi = apiRef.current;
      if (gridApi && !gridApi.isDestroyed()) gridApi.refreshServerSide({ purge: true });
    }, quickSearchDebounceMs);
    return () => clearTimeout(timer);
  }, [quickSearch, quickSearchDebounceMs]);

  const [rowCount, setRowCount] = useState<number | undefined>(undefined);
  const [rowsError, setRowsError] = useState<unknown>(undefined);
  const [filterActive, setFilterActive] = useState(false);

  // Another grid: its view starts afresh (the search box too).
  useEffect(() => {
    setRowCount(undefined);
    setRowsError(undefined);
    setQuickSearch('');
    appliedQuickSearch.current = '';
  }, [gridId]);

  const getQuickSearch = useCallback(() => appliedQuickSearch.current, []);

  const datasource = useMemo(() => {
    if (!schema) return undefined;
    return createServerSideDatasource({
      client,
      gridId,
      schema,
      getQuickSearch,
      onRowsLoaded: (event) => {
        setRowsError(undefined);
        if (event.isRoot) setRowCount(event.rowCount);
      },
      onError: (error, query) => {
        setRowsError(error);
        latest.current.onError?.(error, { query });
      },
    });
  }, [client, gridId, schema, getQuickSearch]);

  const columnDefs = useMemo(
    () =>
      schema
        ? toColumnDefs(schema, {
            client,
            gridId,
            getQuickSearch,
            overrides: columnOverrides,
            onValuesError: (error, column) => latest.current.onError?.(error, { column }),
          })
        : [],
    [schema, client, gridId, getQuickSearch, columnOverrides],
  );

  const caps = schema ? capabilitiesOf(schema) : undefined;
  const groupingEnabled = !!caps?.grouping && !!schema?.columns.some((c) => c.groupable);
  const aggregationEnabled = !!caps?.aggregation && !!schema?.columns.some((c) => c.aggFuncs?.length);

  const sideBar = useMemo<SideBarDef>(
    () => ({
      toolPanels: [
        {
          id: 'columns',
          labelDefault: 'Columns',
          labelKey: 'columns',
          iconKey: 'columns',
          toolPanel: 'agColumnsToolPanel',
          toolPanelParams: {
            suppressPivotMode: true,
            suppressPivots: true,
            suppressRowGroups: !groupingEnabled,
            suppressValues: !aggregationEnabled,
          },
        },
        { id: 'filters', labelDefault: 'Filters', labelKey: 'filters', iconKey: 'filter', toolPanel: 'agFiltersToolPanel' },
      ],
    }),
    [groupingEnabled, aggregationEnabled],
  );

  const onGridReady = useCallback((event: GridReadyEvent) => {
    apiRef.current = event.api;
    setApi(event.api);
  }, []);

  const onFilterChanged = useCallback((event: FilterChangedEvent) => {
    setFilterActive(Object.keys(event.api.getFilterModel() ?? {}).length > 0);
  }, []);

  const getRowId = useMemo(() => (schema ? createGetRowId(schema) : undefined), [schema]);

  const gridProps = useMemo<ServerGridAgGridProps>(
    () => ({
      theme,
      rowModelType: 'serverSide',
      serverSideDatasource: datasource,
      columnDefs,
      defaultColDef: DEFAULT_COL_DEF,
      autoGroupColumnDef: { headerName: 'Group', minWidth: 220 },
      getRowId,
      getChildCount: (data: unknown) => getGroupChildCount(data) ?? 0,
      cacheBlockSize: Math.min(cacheBlockSize, MAX_BLOCK_SIZE),
      maxBlocksInCache,
      blockLoadDebounceMillis: 50,
      purgeClosedRowNodes: true,
      serverSideSortAllLevels: true,
      rowGroupPanelShow: groupingEnabled ? 'always' : 'never',
      suppressAggFuncInHeader: false,
      sideBar,
      enableFilterHandlers: true,
      onGridReady,
      onFilterChanged,
    }),
    [theme, datasource, columnDefs, getRowId, cacheBlockSize, maxBlocksInCache, groupingEnabled, sideBar, onGridReady, onFilterChanged],
  );

  const refresh = useCallback(() => {
    const gridApi = apiRef.current;
    if (gridApi && !gridApi.isDestroyed()) gridApi.refreshServerSide({ purge: true });
  }, []);

  const clearFilters = useCallback(() => {
    const gridApi = apiRef.current;
    const hadQuickSearch = appliedQuickSearch.current !== '';
    appliedQuickSearch.current = '';
    setQuickSearch('');
    if (!gridApi || gridApi.isDestroyed()) return;
    const hadFilters = Object.keys(gridApi.getFilterModel() ?? {}).length > 0;
    // setFilterModel triggers a reload that already picks up the cleared quick search.
    if (hadFilters) gridApi.setFilterModel(null);
    else if (hadQuickSearch) gridApi.refreshServerSide({ purge: true });
  }, []);

  return {
    schema,
    error: schemaState.gridId === gridId && schemaState.error ? schemaState.error : rowsError,
    loading: !schema && !(schemaState.gridId === gridId && schemaState.error),
    gridProps,
    quickSearch,
    setQuickSearch,
    api,
    client,
    rowCount,
    filterActive,
    clearFilters,
    refresh,
  };
}
