'use client';

import type { ColDef, ICellRendererParams } from 'ag-grid-community';
import Link from 'next/link';
import type { GridSchema } from '@servergrid/ag-grid';
import { registerServerGridModules, ServerGrid } from '@servergrid/ag-grid/react';

// Once per page; without a key AG Grid Enterprise runs with a watermark.
registerServerGridModules(process.env.NEXT_PUBLIC_AG_GRID_LICENSE_KEY);

function SideBadge({ value }: ICellRendererParams) {
  if (value == null || value === '') return null;
  return <span className={`badge badge-${String(value).toLowerCase()}`}>{String(value)}</span>;
}

function StatusPill({ value }: ICellRendererParams) {
  if (value == null || value === '') return null;
  return <span className={`pill pill-${String(value).toLowerCase()}`}>{String(value)}</span>;
}

// Module constant: a stable reference keeps column definitions from being rebuilt on every render.
const columnOverrides: Record<string, Partial<ColDef>> = {
  side: { cellRenderer: SideBadge, width: 110 },
  status: { cellRenderer: StatusPill, width: 130 },
};

export function GridView({ gridId, initialSchema }: { gridId: string; initialSchema: GridSchema }) {
  return (
    <ServerGrid
      gridId={gridId}
      initialSchema={initialSchema}
      columnOverrides={columnOverrides}
      // Trader links navigate client-side through Next's router instead of reloading the page.
      renderLink={(link) => <Link {...link} />}
      height="100%"
    />
  );
}
