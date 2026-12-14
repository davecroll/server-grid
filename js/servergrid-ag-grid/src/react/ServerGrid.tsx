'use client';

import { AgGridReact } from 'ag-grid-react';
import { useMemo, type CSSProperties, type ReactNode } from 'react';
import { isServerGridError } from '../client';
import { capabilitiesOf } from '../protocol';
import { useServerGrid, type UseServerGridOptions, type UseServerGridResult } from './useServerGrid';

export interface ServerGridProps extends UseServerGridOptions {
  /** Toolbar title. Defaults to the schema title. */
  title?: ReactNode;
  /** Height of the whole component (toolbar + grid). Default 600. Use '100%' inside a sized flex parent. */
  height?: number | string;
  /** Placeholder of the quick-search box. Default 'Search…'. */
  searchPlaceholder?: string;
  /** Show the toolbar (title, quick search, status, clear filters). Default true. */
  toolbar?: boolean;
  /** Extra toolbar content rendered at the right end, e.g. links or buttons. */
  toolbarContent?: ReactNode | ((grid: UseServerGridResult) => ReactNode);
  className?: string;
  style?: CSSProperties;
}

/** Describes an error for display (problem-details title/detail when available). */
export function describeError(error: unknown): string {
  if (isServerGridError(error)) return error.message;
  if (error instanceof Error) return error.message;
  return String(error);
}

const styles = {
  root: { display: 'flex', flexDirection: 'column', gap: 8, minHeight: 0 } satisfies CSSProperties,
  toolbar: { display: 'flex', alignItems: 'center', gap: 12, flexWrap: 'wrap' } satisfies CSSProperties,
  title: { fontSize: 16, fontWeight: 600, margin: 0, marginRight: 'auto' } satisfies CSSProperties,
  search: {
    font: 'inherit',
    fontSize: 14,
    padding: '6px 10px',
    border: '1px solid #c9ced6',
    borderRadius: 6,
    minWidth: 220,
  } satisfies CSSProperties,
  status: { fontSize: 13, color: '#5b6472', whiteSpace: 'nowrap' } satisfies CSSProperties,
  error: { fontSize: 13, color: '#b42318' } satisfies CSSProperties,
  button: {
    font: 'inherit',
    fontSize: 13,
    padding: '6px 12px',
    border: '1px solid #c9ced6',
    borderRadius: 6,
    background: '#fff',
    cursor: 'pointer',
  } satisfies CSSProperties,
  gridWrap: { flex: 1, minHeight: 0 } satisfies CSSProperties,
  message: {
    flex: 1,
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    border: '1px dashed #c9ced6',
    borderRadius: 8,
    color: '#5b6472',
    padding: 24,
    textAlign: 'center',
  } satisfies CSSProperties,
};

/** A ready-made AG Grid (Server-Side Row Model) over a ServerGrid API endpoint, with a small toolbar. */
export function ServerGrid(props: ServerGridProps) {
  const {
    title,
    height = 600,
    searchPlaceholder = 'Search…',
    toolbar = true,
    toolbarContent,
    className,
    style,
    ...hookOptions
  } = props;
  const grid = useServerGrid(hookOptions);
  const { schema, error, loading, gridProps, quickSearch, setQuickSearch, rowCount, filterActive, clearFilters } = grid;

  const countFormat = useMemo(() => new Intl.NumberFormat(hookOptions.locale ?? 'en-US'), [hookOptions.locale]);
  const quickSearchEnabled = schema ? capabilitiesOf(schema).quickSearch : false;
  const schemaFailed = !schema && !loading;

  let status: ReactNode = null;
  if (loading) status = <span style={styles.status}>Loading…</span>;
  else if (error) status = <span style={styles.error} role="alert">{describeError(error)}</span>;
  else if (rowCount !== undefined) {
    const grouped = (grid.api?.getRowGroupColumns().length ?? 0) > 0;
    status = (
      <span style={styles.status}>
        {countFormat.format(rowCount)} {grouped ? (rowCount === 1 ? 'group' : 'groups') : rowCount === 1 ? 'row' : 'rows'}
      </span>
    );
  }

  return (
    <div className={['sg-server-grid', className].filter(Boolean).join(' ')} style={{ ...styles.root, height, ...style }}>
      {toolbar && (
        <div className="sg-toolbar" style={styles.toolbar}>
          <h2 className="sg-title" style={styles.title}>
            {title ?? schema?.title ?? hookOptions.gridId}
          </h2>
          {quickSearchEnabled && (
            <input
              className="sg-search"
              type="search"
              placeholder={searchPlaceholder}
              aria-label="Quick search"
              value={quickSearch}
              onChange={(e) => setQuickSearch(e.target.value)}
              style={styles.search}
            />
          )}
          <span className="sg-status">{status}</span>
          <button
            type="button"
            className="sg-clear"
            onClick={clearFilters}
            disabled={!filterActive && quickSearch === ''}
            style={{ ...styles.button, opacity: !filterActive && quickSearch === '' ? 0.5 : 1 }}
          >
            Clear filters
          </button>
          {typeof toolbarContent === 'function' ? toolbarContent(grid) : toolbarContent}
        </div>
      )}
      {schema ? (
        <div className="sg-grid" style={styles.gridWrap}>
          <AgGridReact {...gridProps} />
        </div>
      ) : (
        <div className="sg-message" style={styles.message}>
          {schemaFailed ? `Could not load grid '${hookOptions.gridId}': ${describeError(error)}` : 'Loading grid…'}
        </div>
      )}
    </div>
  );
}
