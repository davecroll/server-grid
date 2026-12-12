import type {
  GridInfo,
  GridQuery,
  GridRowsResult,
  GridSchema,
  GridValuesQuery,
  GridValuesResult,
} from './protocol';

export interface ServerGridClientOptions {
  /** Base URL of the grids endpoint, e.g. `/api/grids` or `https://api.example.com/api/grids`. */
  baseUrl: string;
  /** Custom fetch (defaults to the global one). */
  fetch?: typeof fetch;
  /** Extra headers sent with every request (e.g. Authorization). A function is evaluated per request. */
  headers?: HeadersInit | (() => HeadersInit | Promise<HeadersInit>);
}

export interface ServerGridClient {
  readonly baseUrl: string;
  listGrids(signal?: AbortSignal): Promise<GridInfo[]>;
  getSchema(gridId: string, signal?: AbortSignal): Promise<GridSchema>;
  getRows(gridId: string, query: GridQuery, signal?: AbortSignal): Promise<GridRowsResult>;
  getValues(gridId: string, query: GridValuesQuery, signal?: AbortSignal): Promise<GridValuesResult>;
}

/** Problem details (RFC 9457) as returned by the API for 4xx/5xx responses. */
export interface ProblemDetails {
  type?: string;
  title?: string;
  detail?: string;
  status?: number;
  [key: string]: unknown;
}

/** Thrown for any non-2xx response. Carries the problem-details `title`/`detail` when the server sent them. */
export class ServerGridError extends Error {
  readonly status: number;
  readonly title?: string;
  readonly detail?: string;
  readonly problem?: ProblemDetails;
  readonly url: string;

  constructor(init: { status: number; url: string; problem?: ProblemDetails; statusText?: string }) {
    const { status, url, problem, statusText } = init;
    const title = typeof problem?.title === 'string' ? problem.title : undefined;
    const detail = typeof problem?.detail === 'string' ? problem.detail : undefined;
    const summary = [title ?? (statusText || `HTTP ${status}`), detail].filter(Boolean).join(': ');
    super(summary);
    this.name = 'ServerGridError';
    this.status = status;
    this.title = title;
    this.detail = detail;
    this.problem = problem;
    this.url = url;
  }
}

export function isServerGridError(error: unknown): error is ServerGridError {
  return error instanceof ServerGridError;
}

export function createServerGridClient(options: ServerGridClientOptions): ServerGridClient {
  const baseUrl = options.baseUrl.replace(/\/+$/, '');
  const doFetch: typeof fetch = options.fetch ?? ((input, init) => globalThis.fetch(input, init));

  async function request<T>(method: 'GET' | 'POST', path: string, body: unknown, signal?: AbortSignal): Promise<T> {
    const url = `${baseUrl}${path}`;
    const extra = typeof options.headers === 'function' ? await options.headers() : options.headers;
    const headers = new Headers(extra);
    headers.set('Accept', 'application/json');
    if (body !== undefined) headers.set('Content-Type', 'application/json');

    const response = await doFetch(url, {
      method,
      headers,
      body: body === undefined ? undefined : JSON.stringify(body),
      signal,
    });

    if (!response.ok) {
      let problem: ProblemDetails | undefined;
      try {
        const text = await response.text();
        if (text) {
          const parsed: unknown = JSON.parse(text);
          if (parsed && typeof parsed === 'object') problem = parsed as ProblemDetails;
          else problem = { detail: String(parsed) };
        }
      } catch {
        // body was not JSON; fall back to the status text
      }
      throw new ServerGridError({ status: response.status, url, problem, statusText: response.statusText });
    }
    return (await response.json()) as T;
  }

  const grid = (id: string) => `/${encodeURIComponent(id)}`;

  return {
    baseUrl,
    listGrids: (signal) => request<GridInfo[]>('GET', '', undefined, signal),
    getSchema: (gridId, signal) => request<GridSchema>('GET', `${grid(gridId)}/schema`, undefined, signal),
    getRows: (gridId, query, signal) => request<GridRowsResult>('POST', `${grid(gridId)}/rows`, query, signal),
    getValues: (gridId, query, signal) => request<GridValuesResult>('POST', `${grid(gridId)}/values`, query, signal),
  };
}
