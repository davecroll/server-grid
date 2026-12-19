'use client';

import { AgGridReact } from 'ag-grid-react';
import type { CSSProperties, ReactNode } from 'react';
import { describeError, GridToolbar } from './parts';
import { useServerGrid, type UseServerGridOptions, type UseServerGridResult } from './useServerGrid';

export { describeError };

export interface ServerGridViewProps {
  /** Toolbar title. Defaults to the schema title. */
  title?: ReactNode;
  /** Height of the whole component (toolbar + grid). Default 600. Use '100%' inside a sized flex parent. */
  height?: number | string;
  /** Placeholder of the default toolbar's search box. Default 'Search…'. */
  searchPlaceholder?: string;
  /**
   * The toolbar. `true` (default): title, search, status and "Clear filters" (`GridToolbar`). `false`: none. A
   * function: your own toolbar contents, from the same parts (`GridTitle`, `GridSearch`, `GridStatus`,
   * `GridClearFilters`) and anything else, e.g. `(grid) => <><GridSearch grid={grid} /><GridStatus grid={grid} /></>`.
   * The parts also work outside the component, given the grid from `useServerGrid` (see `grid`).
   */
  toolbar?: boolean | ((grid: UseServerGridResult) => ReactNode);
  /** Extra content at the end of the default toolbar, e.g. links or buttons. */
  toolbarContent?: ReactNode | ((grid: UseServerGridResult) => ReactNode);
  /** Added to the root element (`sg-server-grid`). See `serverGridCss` for the classes and custom properties. */
  className?: string;
  style?: CSSProperties;
  /** Leave out the default styles (`serverGridCss`), to style every class from scratch. Default false. */
  unstyled?: boolean;
}

/**
 * `ServerGrid`'s props: the grid's options (`gridId`, `columnOverrides`, ...), or `grid`, a grid made with
 * `useServerGrid` by the page, so that the page can place its parts (`GridSearch`, ...) outside the component.
 */
export type ServerGridProps = ServerGridViewProps &
  ((UseServerGridOptions & { grid?: undefined }) | { grid: UseServerGridResult; gridId?: undefined });

/**
 * The component's default look. Every rule is wrapped in `:where()`, so it has no specificity: any rule of the page's
 * own on these classes wins, without `!important`. The custom properties set the common things in one place, e.g.
 * `.my-page .sg-server-grid { --sg-accent: #0b5cad; --sg-radius: 0; }`.
 *
 * Classes: `sg-server-grid` (root), `sg-toolbar`, `sg-title`, `sg-search`, `sg-status`, `sg-error`, `sg-clear`,
 * `sg-grid` (wraps AG Grid) and `sg-message` (loading or failed). The rules apply inside `.sg-server-grid`: toolbar
 * parts a page places elsewhere are its own to style. AG Grid itself is styled by its theme
 * (`gridOptions.theme`).
 */
export const serverGridCss = `
:where(.sg-server-grid) {
  --sg-gap: 8px;
  --sg-font-size: 14px;
  --sg-border: #c9ced6;
  --sg-radius: 6px;
  --sg-muted: #5b6472;
  --sg-error: #b42318;
  --sg-accent: #2563eb;
  --sg-control-bg: #fff;
  --sg-control-padding: 6px 10px;
  display: flex; flex-direction: column; gap: var(--sg-gap); min-height: 0;
}
:where(.sg-server-grid .sg-toolbar) { display: flex; align-items: center; gap: 12px; flex-wrap: wrap; }
:where(.sg-server-grid .sg-title) { font-size: 16px; font-weight: 600; margin: 0; margin-right: auto; }
:where(.sg-server-grid .sg-search) {
  font: inherit; font-size: var(--sg-font-size); padding: var(--sg-control-padding); min-width: 220px;
  border: 1px solid var(--sg-border); border-radius: var(--sg-radius); background: var(--sg-control-bg);
}
:where(.sg-server-grid .sg-search:focus-visible) { outline: 2px solid var(--sg-accent); outline-offset: -1px; }
:where(.sg-server-grid .sg-status) { font-size: 13px; color: var(--sg-muted); white-space: nowrap; }
:where(.sg-server-grid .sg-error) { font-size: 13px; color: var(--sg-error); }
:where(.sg-server-grid .sg-clear) {
  font: inherit; font-size: 13px; padding: var(--sg-control-padding); cursor: pointer;
  border: 1px solid var(--sg-border); border-radius: var(--sg-radius); background: var(--sg-control-bg);
}
:where(.sg-server-grid .sg-clear:disabled) { opacity: 0.5; cursor: default; }
:where(.sg-server-grid .sg-grid) { flex: 1; min-height: 0; }
:where(.sg-server-grid .sg-message) {
  flex: 1; display: flex; align-items: center; justify-content: center; padding: 24px; text-align: center;
  border: 1px dashed var(--sg-border); border-radius: 8px; color: var(--sg-muted);
}
`;

/**
 * A ready-made AG Grid (Server-Side Row Model) over a ServerGrid API endpoint, with a toolbar. Give it the grid's
 * options, or a grid from `useServerGrid` to lay its parts out yourself:
 *
 * ```tsx
 * const grid = useServerGrid({ gridId: 'trades' });
 * <GridSearch grid={grid} className="my-search" />   // anywhere on the page
 * <ServerGrid grid={grid} toolbar={false} />
 * ```
 */
export function ServerGrid(props: ServerGridProps) {
  if (props.grid) return <ServerGridView {...props} grid={props.grid} />;
  return <OwnServerGrid {...(props as ServerGridViewProps & UseServerGridOptions)} />;
}

function OwnServerGrid(props: ServerGridViewProps & UseServerGridOptions) {
  const { title, height, searchPlaceholder, toolbar, toolbarContent, className, style, unstyled, ...hookOptions } = props;
  const grid = useServerGrid(hookOptions);
  const view = { title, height, searchPlaceholder, toolbar, toolbarContent, className, style, unstyled };
  return <ServerGridView {...view} grid={grid} />;
}

function ServerGridView(props: ServerGridViewProps & { grid: UseServerGridResult }) {
  const {
    grid,
    title,
    height = 600,
    searchPlaceholder,
    toolbar = true,
    toolbarContent,
    className,
    style,
    unstyled = false,
  } = props;
  const { schema, error, loading, gridProps, gridId } = grid;

  return (
    <div className={['sg-server-grid', className].filter(Boolean).join(' ')} style={{ height, ...style }}>
      {/* No specificity (:where), so the page's own rules win; identical copies in several grids are harmless. */}
      {!unstyled && <style>{serverGridCss}</style>}
      {toolbar === true && (
        <GridToolbar grid={grid} title={title} searchPlaceholder={searchPlaceholder}>
          {typeof toolbarContent === 'function' ? toolbarContent(grid) : toolbarContent}
        </GridToolbar>
      )}
      {typeof toolbar === 'function' && <div className="sg-toolbar">{toolbar(grid)}</div>}
      {schema ? (
        <div className="sg-grid">
          <AgGridReact {...gridProps} />
        </div>
      ) : (
        <div className="sg-message">
          {!loading ? `Could not load grid '${gridId}': ${describeError(error)}` : 'Loading grid…'}
        </div>
      )}
    </div>
  );
}
