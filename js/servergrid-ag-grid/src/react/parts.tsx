'use client';

import { useMemo, type ChangeEvent, type InputHTMLAttributes, type ReactNode } from 'react';
import { isServerGridError } from '../client';
import { capabilitiesOf } from '../protocol';
import type { UseServerGridResult } from './useServerGrid';

/*
 * The parts of a grid's toolbar, each wired to a grid made by `useServerGrid`. `ServerGrid`'s default toolbar is made
 * of them; a page that wants another layout puts them where it likes (above the grid, in a form of its own), or
 * wires its own controls with `useGridSearch`. Each part has an `sg-` class and no styles of its own beyond
 * `serverGridCss`, which applies inside `.sg-server-grid`; parts placed elsewhere are the page's to style.
 */

/** Describes an error for display (problem-details title/detail when available). */
export function describeError(error: unknown): string {
  if (isServerGridError(error)) return error.message;
  if (error instanceof Error) return error.message;
  return String(error);
}

export interface GridSearchState {
  /** False when the grid has no quick search (its schema says so) or has not loaded yet: show no box. */
  enabled: boolean;
  /** The search text; the grid searches for it once typing pauses. */
  value: string;
  setValue: (value: string) => void;
  /** Props for an `<input>` of your own: `<input {...search.inputProps} className="mine" />`. */
  inputProps: Pick<InputHTMLAttributes<HTMLInputElement>, 'type' | 'value' | 'onChange' | 'placeholder' | 'aria-label'> & {
    value: string;
  };
}

/**
 * Wires a search box of your own to a grid: `<input {...useGridSearch(grid).inputProps} />`. The text is the grid's
 * (`grid.quickSearch`), so "Clear filters" empties the box, and the grid searches once typing pauses.
 */
export function useGridSearch(grid: UseServerGridResult, options: { placeholder?: string } = {}): GridSearchState {
  const { schema, quickSearch, setQuickSearch } = grid;
  const placeholder = options.placeholder ?? 'Search…';
  const enabled = schema ? capabilitiesOf(schema).quickSearch : false;
  return useMemo(
    () => ({
      enabled,
      value: quickSearch,
      setValue: setQuickSearch,
      inputProps: {
        type: 'search',
        value: quickSearch,
        onChange: (e: ChangeEvent<HTMLInputElement>) => setQuickSearch(e.target.value),
        placeholder,
        'aria-label': placeholder,
      },
    }),
    [enabled, quickSearch, setQuickSearch, placeholder],
  );
}

type InputProps = Omit<InputHTMLAttributes<HTMLInputElement>, 'type' | 'value' | 'onChange'>;

/** The grid's search box (class `sg-search`), anywhere on the page. Renders nothing when the grid has no quick search. */
export function GridSearch({ grid, placeholder, className, ...rest }: { grid: UseServerGridResult } & InputProps) {
  const search = useGridSearch(grid, { placeholder });
  if (!search.enabled) return null;
  return <input {...rest} {...search.inputProps} className={['sg-search', className].filter(Boolean).join(' ')} />;
}

/** The grid's title (class `sg-title`): `children`, else the schema's title, else its id. */
export function GridTitle({ grid, children, className }: { grid: UseServerGridResult; children?: ReactNode; className?: string }) {
  return <h2 className={['sg-title', className].filter(Boolean).join(' ')}>{children ?? grid.schema?.title ?? grid.gridId}</h2>;
}

/** "Loading…", the last error, or the row (or group) count (class `sg-status`). */
export function GridStatus({ grid, className }: { grid: UseServerGridResult; className?: string }) {
  const { loading, error, rowCount, api, locale } = grid;
  const countFormat = useMemo(() => new Intl.NumberFormat(locale ?? 'en-US'), [locale]);
  let status: ReactNode = null;
  if (loading) status = 'Loading…';
  else if (error)
    status = (
      <span className="sg-error" role="alert">
        {describeError(error)}
      </span>
    );
  else if (rowCount !== undefined) {
    const grouped = (api?.getRowGroupColumns().length ?? 0) > 0;
    status = `${countFormat.format(rowCount)} ${grouped ? (rowCount === 1 ? 'group' : 'groups') : rowCount === 1 ? 'row' : 'rows'}`;
  }
  return <span className={['sg-status', className].filter(Boolean).join(' ')}>{status}</span>;
}

/** Clears the column filters and the search text (class `sg-clear`); disabled when there are none. */
export function GridClearFilters({
  grid,
  children = 'Clear filters',
  className,
}: {
  grid: UseServerGridResult;
  children?: ReactNode;
  className?: string;
}) {
  return (
    <button
      type="button"
      className={['sg-clear', className].filter(Boolean).join(' ')}
      onClick={grid.clearFilters}
      disabled={!grid.filterActive && grid.quickSearch === ''}
    >
      {children}
    </button>
  );
}

/**
 * The default toolbar (class `sg-toolbar`): title, search, status and "Clear filters", then `children`. Build your
 * own from the same parts for another arrangement.
 */
export function GridToolbar({
  grid,
  title,
  searchPlaceholder,
  children,
}: {
  grid: UseServerGridResult;
  title?: ReactNode;
  searchPlaceholder?: string;
  children?: ReactNode;
}) {
  return (
    <div className="sg-toolbar">
      <GridTitle grid={grid}>{title}</GridTitle>
      <GridSearch grid={grid} placeholder={searchPlaceholder} />
      <GridStatus grid={grid} />
      <GridClearFilters grid={grid} />
      {children}
    </div>
  );
}
