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
 * Open trades with workflow buttons. The rows come from the database; the buttons come from the "workflow" extra,
 * which a service outside the database computes for each page of rows. After an action the grid reloads, so the
 * row shows its new status and actions (or leaves the queue).
 */
export function Queue({ initialSchema }: { initialSchema: GridSchema }) {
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
    <div className="grid-page">
      <p className="grid-desc">
        Open trades. The buttons come from a workflow service, not the query: trades over their desk&apos;s risk limit
        must be escalated before they can be confirmed, and escalations live only in that service.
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
    </div>
  );
}
