'use client';

import type { ColDef, ICellRendererParams } from 'ag-grid-community';
import { isServerGridError, type GridSchema } from '@servergrid/ag-grid';
import { registerServerGridModules, ServerGrid } from '@servergrid/ag-grid/react';
import Link from 'next/link';
import { useCallback, useState } from 'react';

registerServerGridModules(process.env.NEXT_PUBLIC_AG_GRID_LICENSE_KEY);

/** The grid's "workflow" extra: what the workflow service says about each trade (TradeWorkItem on the server). */
interface Workflow {
  actions: string[];
  hold?: string;
}

type QueueRow = { id: number; workflow?: Workflow };

/** Runs a workflow action through the sample API; the error message when the workflow refuses it. */
async function runAction(id: number, action: string): Promise<string | undefined> {
  const response = await fetch(`/api/trade-queue/${id}/${encodeURIComponent(action)}`, { method: 'POST' });
  if (response.ok) return undefined;
  const problem = (await response.json().catch(() => undefined)) as { title?: string; detail?: string } | undefined;
  return [problem?.title, problem?.detail].filter(Boolean).join(' ') || `The API returned ${response.status}.`;
}

/**
 * Row extras: the rows come from the database; the buttons come from the "workflow" extra, which a service outside
 * the database computes for each page of rows (TradeQueueGrid.cs). After an action the grid reloads, so the row shows
 * its new status and actions, or leaves the grid.
 */
export function RowExtrasExample({ initialSchema }: { initialSchema: GridSchema }) {
  const [message, setMessage] = useState<string | null>(null);

  const customizeColumns = useCallback(
    (columns: ColDef[]): ColDef[] => [
      ...columns,
      {
        colId: 'hold',
        headerName: 'Held because',
        width: 220,
        valueGetter: ({ data }) => (data as QueueRow | undefined)?.workflow?.hold ?? '',
      },
      {
        colId: 'actions',
        headerName: 'Actions',
        width: 200,
        pinned: 'right',
        cellRenderer: ({ data, node, api }: ICellRendererParams<QueueRow>) =>
          data && !node.group
            ? data.workflow?.actions.map((action) => (
                <button
                  key={action}
                  type="button"
                  className="row-action"
                  onClick={async () => {
                    const error = await runAction(data.id, action);
                    setMessage(error ?? `Trade #${data.id}: ${action} done.`);
                    api.refreshServerSide();
                  }}
                >
                  {action}
                </button>
              ))
            : null,
      },
    ],
    [],
  );

  return (
    <>
      <p className="grid-desc">
        Try it: a trade over its desk&apos;s limit must be escalated, then released, before it can be confirmed. The
        escalation is kept only by the workflow service, yet the row&apos;s buttons follow it.
      </p>
      {message && (
        <p className="row-details" role="status">
          {message}{' '}
          <button type="button" className="row-action" onClick={() => setMessage(null)}>
            Close
          </button>
        </p>
      )}
      <ServerGrid
        gridId="trade-queue"
        initialSchema={initialSchema}
        customizeColumns={customizeColumns}
        renderLink={(link) => <Link {...link} />}
        onError={(error) => setMessage(isServerGridError(error) ? error.message : String(error))}
        height="100%"
      />
    </>
  );
}
