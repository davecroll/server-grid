'use client';

import type { ColDef, ICellRendererParams } from 'ag-grid-community';
import { allOf, type GridSchema } from '@servergrid/ag-grid';
import { registerServerGridModules, ServerGrid } from '@servergrid/ag-grid/react';
import Link from 'next/link';
import { useCallback, useState } from 'react';

registerServerGridModules(process.env.NEXT_PUBLIC_AG_GRID_LICENSE_KEY);

type TradeRow = Record<string, unknown>;

/**
 * The trades grid narrowed by the page's own controls (desk, date, open trades only), with a page-only "Details"
 * column. The grid's column filters, sorting, grouping and search still work within what the page picked.
 */
export function Blotter({ initialSchema, desks }: { initialSchema: GridSchema; desks: string[] }) {
  const [desk, setDesk] = useState(desks[0] ?? '');
  const [from, setFrom] = useState('');
  const [openOnly, setOpenOnly] = useState(false);
  const [selected, setSelected] = useState<TradeRow | null>(null);

  // ANDed with the grid's own filters on every request. A new object each render is fine: the grid reloads only
  // when the filter's value changes.
  const externalFilter = allOf([
    desk ? { type: 'set', column: 'desk', values: [desk] } : null,
    from ? { type: 'condition', column: 'tradeDate', operator: 'greaterThanOrEqual', value: from } : null,
    openOnly ? { type: 'set', column: 'status', values: ['Settled', 'Cancelled'], exclude: true } : null,
  ]);

  // A page-only column first, and no desk column (the page picks the desk). Stable: setSelected never changes.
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

  return (
    <div className="grid-page">
      <form className="page-filters" onSubmit={(e) => e.preventDefault()}>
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
        gridId="trades"
        initialSchema={initialSchema}
        title={`${desk} blotter`}
        externalFilter={externalFilter}
        customizeColumns={customizeColumns}
        renderLink={(link) => <Link {...link} />}
        height="100%"
      />
    </div>
  );
}
