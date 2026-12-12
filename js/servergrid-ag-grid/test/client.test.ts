import { describe, expect, it, vi } from 'vitest';
import { createServerGridClient, isServerGridError, ServerGridError } from '../src';

const json = (body: unknown, status = 200, contentType = 'application/json') =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': contentType } });

describe('createServerGridClient', () => {
  it('calls the protocol endpoints', async () => {
    const fetch = vi.fn(async () => json({ ok: true }));
    const client = createServerGridClient({ baseUrl: 'http://api/api/grids/', fetch, headers: { Authorization: 'Bearer t' } });
    await client.listGrids();
    await client.getSchema('trades x');
    await client.getRows('trades', { startRow: 0, endRow: 100 });
    await client.getValues('trades', { column: 'desk', limit: 10 });

    const calls = fetch.mock.calls as unknown as [string, RequestInit][];
    expect(calls.map(([url, init]) => `${init.method} ${url}`)).toEqual([
      'GET http://api/api/grids',
      'GET http://api/api/grids/trades%20x/schema',
      'POST http://api/api/grids/trades/rows',
      'POST http://api/api/grids/trades/values',
    ]);
    expect(JSON.parse(calls[2][1].body as string)).toEqual({ startRow: 0, endRow: 100 });
    const headers = calls[2][1].headers as Headers;
    expect(headers.get('Authorization')).toBe('Bearer t');
    expect(headers.get('Content-Type')).toBe('application/json');
  });

  it('throws a typed error carrying problem details', async () => {
    const fetch = vi.fn(async () =>
      json({ title: 'Invalid query', detail: "Unknown column 'foo'.", status: 400 }, 400, 'application/problem+json'),
    );
    const client = createServerGridClient({ baseUrl: '/api/grids', fetch });
    const error = await client.getRows('trades', { startRow: 0, endRow: 1 }).catch((e: unknown) => e);
    expect(isServerGridError(error)).toBe(true);
    const e = error as ServerGridError;
    expect(e.status).toBe(400);
    expect(e.title).toBe('Invalid query');
    expect(e.detail).toBe("Unknown column 'foo'.");
    expect(e.message).toBe("Invalid query: Unknown column 'foo'.");
  });

  it('falls back to the status text for non-JSON errors', async () => {
    const fetch = vi.fn(async () => new Response('oops', { status: 404, statusText: 'Not Found' }));
    const client = createServerGridClient({ baseUrl: '/api/grids', fetch });
    const e = (await client.getSchema('nope').catch((x: unknown) => x)) as ServerGridError;
    expect(e.status).toBe(404);
    expect(e.message).toBe('Not Found');
  });
});
