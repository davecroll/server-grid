import { connection } from 'next/server';
import { createServerGridClient, isServerGridError, type GridInfo, type GridSchema } from '@servergrid/ag-grid';

/** ASP.NET API base URL (set by the Aspire AppHost as API_URL). */
export const API_URL = (process.env.API_URL || 'http://localhost:5100').replace(/\/+$/, '');

/** Optional base URL of the Blazor sample, for "compare with Blazor" links. */
export const BLAZOR_URL = process.env.BLAZOR_URL?.replace(/\/+$/, '') || undefined;

/** Short descriptions of the sample grids registered by ServerGrid.Sample.Api. */
/**
 * Where a grid is shown: its own page when the sample has one (the queue's buttons live there), otherwise the generic
 * grid page, which shows the columns only. The same path serves both apps.
 */
export function gridPagePath(gridId: string): string {
  return gridId === 'trade-queue' ? '/queue' : `/grids/${encodeURIComponent(gridId)}`;
}

export const SAMPLE_GRIDS: Record<string, string> = {
  trades: 'EF Core over Postgres. Quick search finds trader names, typos allowed, closest first.',
  'trades-sql': 'The same grid over raw SQL through ADO.NET (ServerGrid.Sql), with the same trader-name search.',
  traders: 'A GridAdapter over an existing service method: filters, sort and paging become its search criteria.',
  'trade-queue': 'Open trades, with the actions a workflow service allows on each (Enrich), as buttons.',
};

export type ApiResult<T> = { ok: true; data: T } | { ok: false; status?: number; message: string };

const serverClient = createServerGridClient({
  baseUrl: `${API_URL}/api/grids`,
  // Always fresh, and don't hang the page if the API is down.
  fetch: (input, init) => fetch(input, { ...init, cache: 'no-store', signal: init?.signal ?? AbortSignal.timeout(8000) }),
});

async function call<T>(load: () => Promise<T>): Promise<ApiResult<T>> {
  await connection(); // render per request, never at build time
  try {
    return { ok: true, data: await load() };
  } catch (error) {
    if (isServerGridError(error)) return { ok: false, status: error.status, message: error.message };
    return { ok: false, message: describeFetchError(error) };
  }
}

function describeFetchError(error: unknown): string {
  const cause = error instanceof Error && error.cause instanceof Error ? error.cause : undefined;
  const code = (cause as { code?: string } | undefined)?.code;
  if (error instanceof Error && (error.name === 'TimeoutError' || error.name === 'AbortError')) {
    return `The API at ${API_URL} did not respond in time.`;
  }
  const reason = code ?? cause?.message ?? (error instanceof Error ? error.message : String(error));
  return `Could not reach the API at ${API_URL} (${reason}). Is the backend running? Set API_URL to point at it.`;
}

export const listGrids = () => call<GridInfo[]>(() => serverClient.listGrids());

export const getSchema = (gridId: string) => call<GridSchema>(() => serverClient.getSchema(gridId));

/** The desks, from the trades grid's value list for the desk column (the same list its desk filter shows). */
export const getDesks = () =>
  call<string[]>(async () => {
    const result = await serverClient.getValues('trades', { column: 'desk', limit: 100 });
    return result.values.filter((v): v is string => typeof v === 'string');
  });

/** One trader with activity totals, from the sample API's /api/traders/{id}. */
export interface TraderSummary {
  id: number;
  name: string;
  trades: number;
  counterparties: number;
  notional: number;
  commission?: number | null;
  firstTrade?: string | null;
  lastTrade?: string | null;
}

/** A trader, or undefined when there is none with that id. */
export const getTrader = (id: number) =>
  call<TraderSummary | undefined>(async () => {
    const response = await fetch(`${API_URL}/api/traders/${id}`, { cache: 'no-store', signal: AbortSignal.timeout(8000) });
    if (response.status === 404) return undefined;
    if (!response.ok) throw new Error(`The API returned ${response.status} for trader ${id}.`);
    return (await response.json()) as TraderSummary;
  });
