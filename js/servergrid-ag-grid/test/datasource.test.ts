import type { IServerSideGetRowsParams } from 'ag-grid-community';
import { describe, expect, it, vi } from 'vitest';
import { createGetRowId, createServerSideDatasource, DEFAULT_LIMITS, getGroupChildCount, getRowId, type GridQuery, type GridRowsResult, type ServerSideRowsRequest } from '../src';
import { flush, mockClient } from './helpers';
import { tradesSchema } from './tradesSchema';

function params(request: Partial<ServerSideRowsRequest>) {
  const p = {
    request: { startRow: 0, endRow: 100, rowGroupCols: [], valueCols: [], pivotCols: [], pivotMode: false, groupKeys: [], filterModel: {}, sortModel: [], ...request },
    success: vi.fn(),
    fail: vi.fn(),
    api: { isDestroyed: () => false },
  };
  return p as unknown as IServerSideGetRowsParams & { success: ReturnType<typeof vi.fn>; fail: ReturnType<typeof vi.fn> };
}

const groupCols = [
  { id: 'region', displayName: 'Region', field: 'region' },
  { id: 'desk', displayName: 'Desk', field: 'desk' },
];

describe('createServerSideDatasource', () => {
  it('passes leaf rows as-is with the row count and quick search', async () => {
    const rows = [{ id: 1 }, { id: 2 }];
    const getRows = vi.fn(async () => ({ rows, rowCount: 42 }));
    const ds = createServerSideDatasource({ client: mockClient({ getRows }), gridId: 'trades', schema: tradesSchema, getQuickSearch: () => 'abc' });
    const p = params({});
    ds.getRows(p);
    await flush();
    expect(getRows).toHaveBeenCalledWith('trades', { startRow: 0, endRow: 100, quickSearch: 'abc' }, expect.any(AbortSignal));
    expect(p.success).toHaveBeenCalledWith({ rowData: rows, rowCount: 42 });
  });

  it("ANDs the external filter with the grid's column filters", async () => {
    const getRows = vi.fn(async () => ({ rows: [], rowCount: 0 }));
    const external = { type: 'set' as const, column: 'desk', values: ['Rates'] };
    const ds = createServerSideDatasource({ client: mockClient({ getRows }), gridId: 'trades', schema: tradesSchema, getExternalFilter: () => external });
    ds.getRows(params({}));
    ds.getRows(params({ filterModel: { region: { filterType: 'text', type: 'equals', filter: 'EMEA' } } }));
    await flush();
    const filters = getRows.mock.calls.map((c) => (c as unknown[])[1] as GridQuery).map((q) => q.filter);
    expect(filters[0]).toEqual(external);
    expect(filters[1]).toEqual({
      type: 'and',
      filters: [external, { type: 'condition', column: 'region', operator: 'equalTo', value: 'EMEA' }],
    });
  });

  it('omits quick search when the schema does not support it', async () => {
    const getRows = vi.fn(async () => ({ rows: [], rowCount: 0 }));
    const schema = { ...tradesSchema, capabilities: { grouping: true, aggregation: true, valueLists: true, quickSearch: false } };
    const ds = createServerSideDatasource({ client: mockClient({ getRows }), gridId: 'trades', schema, getQuickSearch: () => 'abc' });
    ds.getRows(params({}));
    await flush();
    expect((getRows.mock.calls[0] as unknown[])[1]).not.toHaveProperty('quickSearch');
  });

  it("asks for the grid's largest block when AG Grid asks for all rows", async () => {
    const getRows = vi.fn(async () => ({ rows: [], rowCount: 0 }));
    const schema = { ...tradesSchema, limits: { ...DEFAULT_LIMITS, maxBlockSize: 250 } };
    const ds = createServerSideDatasource({ client: mockClient({ getRows }), gridId: 'trades', schema });
    ds.getRows(params({ startRow: undefined, endRow: undefined }));
    await flush();
    expect((getRows.mock.calls[0] as unknown[])[1]).toStrictEqual({ startRow: 0, endRow: 250 });
  });

  it('converts group rows into AG Grid data objects', async () => {
    const getRows = vi.fn(async () => ({
      groups: [
        { key: 'FX', childCount: 10, aggregates: { notional: 123.5 } },
        { key: null, childCount: 2, aggregates: { notional: 1 } },
      ],
      rowCount: 2,
    }));
    const ds = createServerSideDatasource({ client: mockClient({ getRows }), gridId: 'trades', schema: tradesSchema });
    const p = params({ rowGroupCols: groupCols, groupKeys: ['EMEA'], valueCols: [{ id: 'notional', displayName: 'N', field: 'notional', aggFunc: 'sum' }] });
    ds.getRows(p);
    await flush();
    const { rowData, rowCount } = p.success.mock.calls[0][0];
    expect(rowCount).toBe(2);
    expect(rowData).toEqual([
      { desk: 'FX', notional: 123.5, __sgChildCount: 10, __sgGroupPath: ['EMEA', 'FX'] },
      { desk: null, notional: 1, __sgChildCount: 2, __sgGroupPath: ['EMEA', null] },
    ]);
    expect(getGroupChildCount(rowData[0])).toBe(10);
    expect(getRowId(rowData[0], tradesSchema)).toBe('["EMEA","FX"]');
  });

  it('infers the end when the row count is unknown and the block is short', async () => {
    const getRows = vi.fn(async () => ({ rows: [{ id: 1 }] }));
    const ds = createServerSideDatasource({ client: mockClient({ getRows }), gridId: 'trades', schema: tradesSchema });
    const p = params({ startRow: 100, endRow: 200 });
    ds.getRows(p);
    await flush();
    expect(p.success).toHaveBeenCalledWith({ rowData: [{ id: 1 }], rowCount: 101 });
  });

  it('aborts and drops requests for an old view when a new view is requested', async () => {
    const pending: { signal: AbortSignal; resolve: (r: GridRowsResult) => void }[] = [];
    const getRows = vi.fn(
      (_id: string, _q: GridQuery, signal?: AbortSignal) =>
        new Promise<GridRowsResult>((resolve, reject) => {
          signal!.addEventListener('abort', () => reject(new DOMException('aborted', 'AbortError')));
          pending.push({ signal: signal!, resolve });
        }),
    );
    const onRowsLoaded = vi.fn();
    const onError = vi.fn();
    let search = 'old';
    const ds = createServerSideDatasource({ client: mockClient({ getRows }), gridId: 'trades', schema: tradesSchema, getQuickSearch: () => search, onRowsLoaded, onError });

    const oldBlock = params({});
    const oldSecondBlock = params({ startRow: 100, endRow: 200 });
    ds.getRows(oldBlock);
    ds.getRows(oldSecondBlock); // same view: both stay in flight
    expect(pending.map((p) => p.signal.aborted)).toEqual([false, false]);

    search = 'new';
    const newBlock = params({});
    ds.getRows(newBlock);
    expect(pending.map((p) => p.signal.aborted)).toEqual([true, true, false]);

    pending[0].resolve({ rows: [{ id: 1 }], rowCount: 1 }); // a late answer for the old view
    pending[2].resolve({ rows: [{ id: 2 }], rowCount: 1 });
    await flush();
    expect(oldBlock.success).not.toHaveBeenCalled();
    // Every aborted request is still settled: AG Grid frees a request slot only on success or fail.
    expect(oldBlock.fail).toHaveBeenCalledTimes(1);
    expect(oldSecondBlock.fail).toHaveBeenCalledTimes(1);
    expect(onError).not.toHaveBeenCalled();
    expect(newBlock.success).toHaveBeenCalledWith({ rowData: [{ id: 2 }], rowCount: 1 });
    expect(onRowsLoaded).toHaveBeenCalledTimes(1);
  });

  it('calls fail and onError on errors', async () => {
    const onError = vi.fn();
    const ds = createServerSideDatasource({
      client: mockClient({ getRows: vi.fn(async () => Promise.reject(new Error('nope'))) }),
      gridId: 'trades',
      schema: tradesSchema,
      onError,
    });
    const p = params({});
    ds.getRows(p);
    await flush();
    expect(p.fail).toHaveBeenCalled();
    expect(onError).toHaveBeenCalledWith(expect.any(Error), { startRow: 0, endRow: 100 });
  });

  it('aborts and ignores in-flight requests once destroyed', async () => {
    let signal: AbortSignal | undefined;
    let resolve!: (v: unknown) => void;
    const getRows = vi.fn((_id: string, _q: unknown, s?: AbortSignal) => {
      signal = s;
      return new Promise<any>((r) => (resolve = r));
    });
    const ds = createServerSideDatasource({ client: mockClient({ getRows }), gridId: 'trades', schema: tradesSchema });
    const p = params({});
    ds.getRows(p);
    ds.destroy();
    expect(signal?.aborted).toBe(true);
    resolve({ rows: [], rowCount: 0 });
    await flush();
    expect(p.success).not.toHaveBeenCalled();
    expect(p.fail).not.toHaveBeenCalled();
    ds.getRows(params({}));
    expect(getRows).toHaveBeenCalledTimes(1);
  });
});

describe('row ids', () => {
  it('uses the row key for leaves', () => {
    const fn = createGetRowId(tradesSchema);
    expect(fn({ data: { id: 100001 }, level: 0 } as any)).toBe('100001');
  });
});
