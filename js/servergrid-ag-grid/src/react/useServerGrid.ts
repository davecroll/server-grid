'use client';

import type { ColDef, ColGroupDef, FilterChangedEvent, GridApi, GridOptions, GridReadyEvent, SideBarDef } from 'ag-grid-community';
import { themeQuartz } from 'ag-grid-community';
import type { CustomCellRendererProps } from 'ag-grid-react';
import { createElement, useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { createServerGridClient, type ServerGridClient, type ServerGridClientOptions } from '../client';
import { narrowToSchema, toColumnDefs } from '../columns';
import { createServerSideDatasource } from '../datasource';
import { capabilitiesOf, limitsOf, type GridFilter, type GridQuery, type GridSchema } from '../protocol';
import { createGetRowId, getGroupChildCount } from '../rows';
import { LinkCell, type RenderLink } from './LinkCell';
import { mergeGridOptions, type ServerGridOptions } from './mergeGridOptions';

/** What failed: the schema, a block of rows (with its query) or a set filter's value list (with its column). */
export type ServerGridErrorContext =
  | { kind: 'schema'; gridId: string }
  | { kind: 'rows'; gridId: string; query: GridQuery }
  | { kind: 'values'; gridId: string; column: string };

export interface UseServerGridOptions {
  gridId: string;
  /** Base URL of the grids API. Default `/api/grids` (same origin; proxy it to the ASP.NET API). */
  baseUrl?: string;
  /** Schema fetched on the server (e.g. in a React Server Component) to save a round trip. Used when its id matches. */
  initialSchema?: GridSchema | null;
  /** Per-column ColDef overrides merged last. Pass a stable reference (module constant or useMemo). */
  columnOverrides?: Record<string, Partial<ColDef>>;
  /**
   * Rewrites the column list built from the schema: reorder it, drop columns, or add page-only ones such as an
   * "Actions" column of buttons. Columns are then kept within what the server supports (`narrowToSchema`): a page
   * can turn sorting or filtering off but not on, and a column the schema lacks is display-only. Pass a stable
   * reference (module function or useCallback).
   */
  customizeColumns?: (columns: ColDef[], schema: GridSchema) => (ColDef | ColGroupDef)[];
  /**
   * Filter set by the page's own controls (a desk picker, a date range), ANDed with the grid's column filters on
   * every request, value lists included. The grid reloads when its value changes, so an inline object is fine.
   * Clear filters leaves it alone. Build it with `allOf`/`anyOf` from condition and set filters on schema columns.
   */
  externalFilter?: GridFilter | null;
  fetch?: typeof fetch;
  headers?: ServerGridClientOptions['headers'];
  /**
   * Renders link columns' anchors, e.g. `(link) => <Link {...link} />` for client-side navigation with the router's
   * link component. Without it, links are plain anchors (`LinkCellRenderer`).
   */
  renderLink?: RenderLink;
  /** Locale for number formats in cells and the row count. Default 'en-US' (the same on the server and in the browser). */
  locale?: string;
  /**
   * The quick-search text, when the page keeps it (in the URL, in its own state): pass it with
   * `onQuickSearchChange`. The grid searches for it after the debounce. Leave it out and the hook keeps the text
   * itself (`quickSearch`/`setQuickSearch`, which `GridSearch` and `useGridSearch` use).
   */
  quickSearch?: string;
  /** Called with every change of the search text: a search box (`GridSearch`), or "Clear filters" emptying it. */
  onQuickSearchChange?: (value: string) => void;
  /** Quick-search debounce. Default 300 ms. */
  quickSearchDebounceMs?: number;
  /**
   * AG Grid options (theme, `cacheBlockSize`, `onCellClicked`, ...), laid over the hook's own. Event handlers run after
   * the hook's instead of replacing them, `defaultColDef` and `autoGroupColumnDef` are merged, and `cacheBlockSize`
   * (default 100) is capped at the grid's `limits.maxBlockSize`. The options that tie the grid to the server (row
   * model, datasource, column definitions, row ids) cannot be set; customise columns with `columnOverrides` or
   * `customizeColumns`. Pass a stable reference (module constant or useMemo).
   */
  gridOptions?: ServerGridOptions;
  /** Called when the schema, a block of rows or a set filter's value list fails to load. */
  onError?: (error: unknown, context: ServerGridErrorContext) => void;
}

/**
 * The props `useServerGrid` builds. Spread them alone, `<AgGridReact {...gridProps} />`: a prop added after the
 * spread replaces the hook's (an `onGridReady` there breaks search and refresh). Put AG Grid options in `gridOptions`.
 */
export type ServerGridAgGridProps = GridOptions;

export interface UseServerGridResult {
  /** The grid's id, as passed in. */
  gridId: string;
  /** The `locale` option: for the row count and number formats. */
  locale: string | undefined;
  schema: GridSchema | null;
  /** Schema load error, or the last row-load error (cleared by the next successful load). */
  error: unknown;
  /** True while the schema is loading. */
  loading: boolean;
  gridProps: ServerGridAgGridProps;
  /** Current quick-search text (applied after the debounce): the `quickSearch` option when the page owns it. */
  quickSearch: string;
  /** Sets the search text; when the page owns it, this calls `onQuickSearchChange` instead. */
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

const defaultRenderLink: RenderLink = ({ href, className, children }) =>
  createElement('a', { href, className }, children);

export function useServerGrid(options: UseServerGridOptions): UseServerGridResult {
  const {
    gridId,
    baseUrl = '/api/grids',
    initialSchema,
    columnOverrides,
    customizeColumns,
    locale,
    quickSearchDebounceMs = 300,
    gridOptions,
  } = options;
  const hasRenderLink = !!options.renderLink;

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
        latest.current.onError?.(error, { kind: 'schema', gridId });
      },
    );
    return () => controller.abort();
  }, [client, gridId, matchingInitial]);

  const schema = schemaState.gridId === gridId ? schemaState.schema : matchingInitial;

  // Quick search: the text is the page's (the quickSearch option) or the hook's state; the applied value lives in a
  // ref the datasource reads per request. A page's starting text applies from the first load.
  const controlledSearch = options.quickSearch !== undefined;
  const [ownQuickSearch, setOwnQuickSearch] = useState('');
  const quickSearch = controlledSearch ? (options.quickSearch ?? '') : ownQuickSearch;
  const appliedQuickSearch = useRef(quickSearch.trim());
  const setQuickSearch = useCallback((value: string) => {
    if (latest.current.quickSearch === undefined) setOwnQuickSearch(value);
    latest.current.onQuickSearchChange?.(value);
  }, []);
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

  // Another grid: its view starts afresh, and so does the search text unless the page owns it.
  useEffect(() => {
    setRowCount(undefined);
    setRowsError(undefined);
    setOwnQuickSearch('');
    appliedQuickSearch.current = (latest.current.quickSearch ?? '').trim();
  }, [gridId]);

  const getQuickSearch = useCallback(() => appliedQuickSearch.current, []);
  const getExternalFilter = useCallback(() => latest.current.externalFilter, []);

  // A new external filter (by value, not identity) reloads the rows.
  const externalFilterKey = JSON.stringify(options.externalFilter ?? null);
  const firstExternalFilter = useRef(true);
  useEffect(() => {
    if (firstExternalFilter.current) {
      firstExternalFilter.current = false;
      return;
    }
    const gridApi = apiRef.current;
    if (gridApi && !gridApi.isDestroyed()) gridApi.refreshServerSide({ purge: true });
  }, [externalFilterKey]);

  const datasource = useMemo(() => {
    if (!schema) return undefined;
    return createServerSideDatasource({
      client,
      gridId,
      schema,
      getQuickSearch,
      getExternalFilter,
      onRowsLoaded: (event) => {
        setRowsError(undefined);
        if (event.isRoot) setRowCount(event.rowCount);
      },
      onError: (error, query) => {
        setRowsError(error);
        latest.current.onError?.(error, { kind: 'rows', gridId, query });
      },
    });
  }, [client, gridId, schema, getQuickSearch, getExternalFilter]);

  // Reads the latest renderLink when a cell renders, so an inline function does not rebuild the columns.
  const linkCellRenderer = useMemo(() => {
    if (!hasRenderLink) return undefined;
    const renderLink: RenderLink = (link) => (latest.current.renderLink ?? defaultRenderLink)(link);
    return (props: CustomCellRendererProps & { linkTemplate: string }) => createElement(LinkCell, { ...props, renderLink });
  }, [hasRenderLink]);

  const columnDefs = useMemo(() => {
    if (!schema) return [];
    const built = toColumnDefs(schema, {
      client,
      gridId,
      getQuickSearch,
      getExternalFilter,
      locale,
      linkCellRenderer,
      overrides: columnOverrides,
      onValuesError: (error, column) => latest.current.onError?.(error, { kind: 'values', gridId, column }),
    });
    return customizeColumns ? narrowToSchema(customizeColumns(built, schema), schema) : built;
  }, [schema, client, gridId, getQuickSearch, getExternalFilter, locale, linkCellRenderer, columnOverrides, customizeColumns]);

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

  const maxBlockSize = schema ? limitsOf(schema).maxBlockSize : Number.MAX_SAFE_INTEGER;

  const gridProps = useMemo<ServerGridAgGridProps>(
    () =>
      mergeGridOptions(
        {
          theme: themeQuartz,
          rowModelType: 'serverSide',
          serverSideDatasource: datasource,
          columnDefs,
          defaultColDef: DEFAULT_COL_DEF,
          autoGroupColumnDef: { headerName: 'Group', minWidth: 220 },
          getRowId,
          getChildCount: (data: unknown) => getGroupChildCount(data) ?? 0,
          cacheBlockSize: 100,
          maxBlocksInCache: 20,
          blockLoadDebounceMillis: 50,
          purgeClosedRowNodes: true,
          serverSideSortAllLevels: true,
          rowGroupPanelShow: groupingEnabled ? 'always' : 'never',
          suppressAggFuncInHeader: false,
          sideBar,
          enableFilterHandlers: true,
          onGridReady,
          onFilterChanged,
        },
        gridOptions,
        { maxBlockSize },
      ),
    [datasource, columnDefs, getRowId, groupingEnabled, sideBar, onGridReady, onFilterChanged, gridOptions, maxBlockSize],
  );

  const refresh = useCallback(() => {
    const gridApi = apiRef.current;
    if (gridApi && !gridApi.isDestroyed()) gridApi.refreshServerSide({ purge: true });
  }, []);

  const quickSearchRef = useRef(quickSearch);
  quickSearchRef.current = quickSearch;
  const clearFilters = useCallback(() => {
    const gridApi = apiRef.current;
    const hadQuickSearch = appliedQuickSearch.current !== '';
    appliedQuickSearch.current = '';
    if (quickSearchRef.current !== '') setQuickSearch('');
    if (!gridApi || gridApi.isDestroyed()) return;
    const hadFilters = Object.keys(gridApi.getFilterModel() ?? {}).length > 0;
    // setFilterModel triggers a reload that already picks up the cleared quick search.
    if (hadFilters) gridApi.setFilterModel(null);
    else if (hadQuickSearch) gridApi.refreshServerSide({ purge: true });
  }, [setQuickSearch]);

  return {
    gridId,
    locale,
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
