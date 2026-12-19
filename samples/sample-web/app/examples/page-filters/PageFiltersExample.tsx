'use client';

import type { ColDef, ICellRendererParams } from 'ag-grid-community';
import { allOf, type GridSchema } from '@servergrid/ag-grid';
import {
  GridClearFilters,
  GridSearch,
  GridStatus,
  GridTitle,
  registerServerGridModules,
  ServerGrid,
  useServerGrid,
} from '@servergrid/ag-grid/react';
import Link from 'next/link';
import { useCallback, useState } from 'react';

registerServerGridModules(process.env.NEXT_PUBLIC_AG_GRID_LICENSE_KEY);

type TradeRow = Record<string, unknown>;

/**
 * Page filters and the grid's parts laid out by the page, over the trades grid:
 * - the page's own controls (desk, date, open trades only) narrow the grid through `externalFilter`;
 * - the grid's search box (`GridSearch`) sits with them, and the toolbar keeps the other parts;
 * - a page-only "Details" column, and no desk column (the page picks the desk);
 * - the toolbar restyled from the page's CSS (`.filters-grid` in globals.css).
 */
export function PageFiltersExample({ initialSchema, desks }: { initialSchema: GridSchema; desks: string[] }) {
  const [desk, setDesk] = useState(desks[0] ?? '');
  const [from, setFrom] = useState('');
  const [openOnly, setOpenOnly] = useState(false);
  const [selected, setSelected] = useState<TradeRow | null>(null);

  // A page-only column first, and no desk column. Stable: setSelected never changes.
  const customizeColumns = useCallback(
    (columns: ColDef[]): ColDef[] => [
      {
        colId: 'details',
        headerName: '',
        width: 90,
        pinned: 'left',
        cellRenderer: ({ data, node }: ICellRendererParams<TradeRow>) =>
          data && !node.group ? (
            <button type="button" className="row-action" onClick={() => setSelected(data)}>
              Details
            </button>
          ) : null,
      },
      ...columns.filter((column) => column.colId !== 'desk'),
    ],
    [],
  );

  // The grid, made here so its parts can go anywhere on the page. The external filter is ANDed with the grid's own
  // filters on every request; a new object each render is fine, the grid reloads only when its value changes.
  const grid = useServerGrid({
    gridId: 'trades',
    initialSchema,
    customizeColumns,
    renderLink: (link) => <Link {...link} />,
    externalFilter: allOf([
      desk ? { type: 'set', column: 'desk', values: [desk] } : null,
      from ? { type: 'condition', column: 'tradeDate', operator: 'greaterThanOrEqual', value: from } : null,
      openOnly ? { type: 'set', column: 'status', values: ['Settled', 'Cancelled'], exclude: true } : null,
    ]),
  });

  return (
    <>
      <form className="page-filters" onSubmit={(e) => e.preventDefault()}>
        <GridSearch grid={grid} className="page-search" placeholder="Search traders…" />
        <label>
          Desk
          <select value={desk} onChange={(e) => setDesk(e.target.value)}>
            {desks.map((d) => (
              <option key={d}>{d}</option>
            ))}
          </select>
        </label>
        <label>
          Traded from
          <input type="date" value={from} onChange={(e) => setFrom(e.target.value)} />
        </label>
        <label className="check">
          <input type="checkbox" checked={openOnly} onChange={(e) => setOpenOnly(e.target.checked)} />
          Open trades only
        </label>
      </form>
      {selected && (
        <p className="row-details">
          Trade #{String(selected.id)}: {String(selected.side)} {String(selected.quantity)} {String(selected.ticker)} at{' '}
          {String(selected.price)}, booked by {String(selected.trader)}.{' '}
          <button type="button" className="row-action" onClick={() => setSelected(null)}>
            Close
          </button>
        </p>
      )}
      <ServerGrid
        grid={grid}
        className="filters-grid"
        height="100%"
        toolbar={(g) => (
          <>
            <GridTitle grid={g}>Trades · {desk}</GridTitle>
            <GridStatus grid={g} />
            <GridClearFilters grid={g} />
          </>
        )}
      />
    </>
  );
}
