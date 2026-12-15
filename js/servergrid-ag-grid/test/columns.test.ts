import type { ColDef, ColGroupDef, IMultiFilterParams, ISetFilterParams } from 'ag-grid-community';
import { describe, expect, it, vi } from 'vitest';
import { fillLink, LinkCellRenderer, narrowToSchema, toColumnDefs, type GridSchema } from '../src';
import { flush, mockClient } from './helpers';
import { tradesSchema } from './tradesSchema';

const byKey = (defs: ColDef[]) => Object.fromEntries(defs.map((d) => [d.colId!, d]));

describe('toColumnDefs', () => {
  const client = mockClient();
  const defs = byKey(toColumnDefs(tradesSchema, { client, gridId: 'trades' }));

  it('maps basic column properties', () => {
    expect(defs.id).toMatchObject({ field: 'id', colId: 'id', headerName: 'Trade #', pinned: 'left', width: 110, sortable: true, hide: false });
    expect(Object.keys(defs)).toHaveLength(tradesSchema.columns.filter((c) => !c.auxiliary).length);
  });

  it('maps cell data types', () => {
    expect(defs.trader.cellDataType).toBe('text');
    expect(defs.notional.cellDataType).toBe('number');
    expect(defs.tradeDate.cellDataType).toBe('dateString');
    expect(defs.bookedAt.cellDataType).toBe('dateTimeString');
    expect(defs.isSettled.cellDataType).toBe('boolean');
    expect(defs.side.cellDataType).toBe('text');
  });

  it('enables grouping and aggregation per schema', () => {
    expect(defs.desk.enableRowGroup).toBe(true);
    expect(defs.instrument.enableRowGroup).toBeUndefined();
    expect(defs.notional).toMatchObject({ enableValue: true, allowedAggFuncs: ['sum', 'avg', 'min', 'max'], defaultAggFunc: 'sum' });
    expect(defs.price).toMatchObject({ enableValue: true, allowedAggFuncs: ['avg', 'min', 'max'], defaultAggFunc: 'avg' });
    expect(defs.trader.enableValue).toBeUndefined();
  });

  it('applies value formatters from the format', () => {
    const fmt = (d: ColDef, value: unknown) => (d.valueFormatter as (p: { value: unknown }) => string)({ value });
    expect(fmt(defs.notional, 1234.5)).toBe('1,234.50');
    expect(fmt(defs.quantity, 1500)).toBe('1,500');
    expect(fmt(defs.id, 100001)).toBe('100001');
    expect(fmt(defs.bookedAt, '2024-03-01T14:05:59')).toBe('2024-03-01 14:05');
    expect(defs.trader.valueFormatter).toBeUndefined();
  });

  it('uses multi filters (condition + set) for text, number and date', () => {
    expect(defs.trader.filter).toBe('agMultiColumnFilter');
    const textFilters = (defs.trader.filterParams as IMultiFilterParams).filters!;
    expect(textFilters.map((f) => f.filter)).toEqual(['agTextColumnFilter', 'agSetColumnFilter']);

    const numberFilters = (defs.notional.filterParams as IMultiFilterParams).filters!;
    expect(numberFilters[0]).toMatchObject({ filter: 'agNumberColumnFilter', filterParams: { inRangeInclusive: true } });
    expect(numberFilters[0].filterParams.filterOptions).not.toContain('blank');
    const commissionFilters = (defs.commission.filterParams as IMultiFilterParams).filters!;
    expect(commissionFilters[0].filterParams.filterOptions).toContain('blank');

    const dateFilters = (defs.tradeDate.filterParams as IMultiFilterParams).filters!;
    expect(dateFilters[0]).toMatchObject({ filter: 'agDateColumnFilter', filterParams: { inRangeInclusive: true } });
    expect(dateFilters[1]).toMatchObject({ filter: 'agSetColumnFilter', filterParams: { refreshValuesOnOpen: true } });
  });

  it('uses a date filter for dateTime and set filters for enum/boolean', () => {
    expect(defs.bookedAt).toMatchObject({ filter: 'agDateColumnFilter', filterParams: { inRangeInclusive: true } });
    expect(defs.side).toMatchObject({ filter: 'agSetColumnFilter', filterParams: { values: ['Buy', 'Sell'] } });
    expect(defs.isSettled.filter).toBe('agSetColumnFilter');
    expect(typeof (defs.isSettled.filterParams as ISetFilterParams).values).toBe('function');
  });

  it('loads set filter values from the server with the current filter and quick search', async () => {
    const getValues = vi.fn(async () => ({ values: ['FX', 'Rates'], hasBlanks: true, truncated: false }));
    const c = mockClient({ getValues });
    const d = byKey(toColumnDefs(tradesSchema, { client: c, gridId: 'trades', getQuickSearch: () => ' apple ' }));
    const setParams = (d.desk.filterParams as IMultiFilterParams).filters![1].filterParams as ISetFilterParams;
    const success = vi.fn();
    const api = { getFilterModel: () => ({ side: { filterType: 'set', values: ['Buy'] } }) };
    (setParams.values as (p: unknown) => void)({ success, api, colDef: {}, column: {} });
    await flush();
    expect(getValues).toHaveBeenCalledWith(
      'trades',
      { column: 'desk', filter: { type: 'set', column: 'side', values: ['Buy'] }, quickSearch: 'apple', limit: 2000 },
    );
    expect(success).toHaveBeenCalledWith(['FX', 'Rates', null]);
  });

  it('falls back to an empty list when loading values fails', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    const c = mockClient({ getValues: vi.fn(async () => Promise.reject(new Error('boom'))) });
    const d = byKey(toColumnDefs(tradesSchema, { client: c, gridId: 'trades' }));
    const success = vi.fn();
    ((d.isSettled.filterParams as ISetFilterParams).values as (p: unknown) => void)({ success, api: { getFilterModel: () => ({}) } });
    await flush();
    expect(success).toHaveBeenCalledWith([]);
    warn.mockRestore();
  });

  it('drops set filters when value lists are not supported', () => {
    const schema: GridSchema = { ...tradesSchema, capabilities: { grouping: true, aggregation: true, valueLists: false, quickSearch: true } };
    const d = byKey(toColumnDefs(schema, { client, gridId: 'trades' }));
    expect(d.trader.filter).toBe('agTextColumnFilter');
    expect(d.notional.filter).toBe('agNumberColumnFilter');
    expect(d.tradeDate.filter).toBe('agDateColumnFilter');
    expect(d.side).toMatchObject({ filter: 'agTextColumnFilter', filterParams: { filterOptions: ['equals', 'notEqual'] } });
    expect(d.isSettled.filter).toBe('agTextColumnFilter');
  });

  it('switches off grouping/aggregation by capability and filters by column flag', () => {
    const schema: GridSchema = {
      ...tradesSchema,
      capabilities: { grouping: false, aggregation: false, valueLists: true, quickSearch: true },
      columns: tradesSchema.columns.map((c) => (c.key === 'notes' ? { ...c, filterable: false } : c)),
    };
    const d = byKey(toColumnDefs(schema, { client, gridId: 'trades' }));
    expect(d.desk.enableRowGroup).toBeUndefined();
    expect(d.notional.enableValue).toBeUndefined();
    expect(d.notes.filter).toBe(false);
  });

  it('leaves out auxiliary columns and renders link columns with the link renderer', () => {
    const defs = toColumnDefs(tradesSchema);
    expect(defs.map((d) => d.colId)).not.toContain('traderId');
    const trader = defs.find((d) => d.colId === 'trader')!;
    expect(trader.cellRenderer).toBe(LinkCellRenderer);
    expect(trader.cellRendererParams).toEqual({ linkTemplate: '/traders/{traderId}' });
    expect(defs.find((d) => d.colId === 'desk')!.cellRenderer).toBeUndefined();
  });

  it('renders link columns with the link cell renderer it is given', () => {
    const Renderer = () => null;
    const trader = toColumnDefs(tradesSchema, { linkCellRenderer: Renderer }).find((d) => d.colId === 'trader')!;
    expect(trader.cellRenderer).toBe(Renderer);
    expect(trader.cellRendererParams).toEqual({ linkTemplate: '/traders/{traderId}' });
  });

  it('fills link templates from row data, URL-encoded', () => {
    expect(fillLink('/traders/{traderId}', { traderId: 42 })).toBe('/traders/42');
    expect(fillLink('/x/{a}/{b}', { a: 'a b', b: 'c/d' })).toBe('/x/a%20b/c%2Fd');
    expect(fillLink('/traders/{traderId}', { traderId: null })).toBeUndefined();
    expect(fillLink('/traders/{traderId}', undefined)).toBeUndefined();
  });

  it('keeps customised columns within what the schema supports', () => {
    const defs = narrowToSchema(
      [
        ...toColumnDefs(tradesSchema).map((d) => (d.colId === 'notes' ? { ...d, enableRowGroup: true, sortable: true } : d)),
        { colId: 'desk', sortable: false, filter: false },
        { headerName: 'Group', children: [{ colId: 'actions', sortable: true, filter: 'agTextColumnFilter' }] },
      ],
      { ...tradesSchema, columns: tradesSchema.columns.map((c) => (c.key === 'notes' ? { ...c, sortable: false } : c)) },
    );
    const notes = defs.find((d) => 'colId' in d && d.colId === 'notes') as ColDef;
    expect(notes).toMatchObject({ enableRowGroup: false, sortable: false });
    expect(defs.filter((d) => 'colId' in d && d.colId === 'desk')[1]).toMatchObject({ sortable: false, filter: false });
    const actions = (defs.at(-1) as ColGroupDef).children[0];
    expect(actions).toMatchObject({ sortable: false, filter: false, enableRowGroup: false, enableValue: false });
  });

  it('asks for value lists within the external filter', async () => {
    const getValues = vi.fn(async () => ({ values: ['EMEA'], hasBlanks: false, truncated: false }));
    const external = { type: 'set' as const, column: 'desk', values: ['Rates'] };
    const region = toColumnDefs(tradesSchema, {
      client: mockClient({ getValues }),
      gridId: 'trades',
      getExternalFilter: () => external,
    }).find((d) => d.colId === 'region')!;
    const setParams = (region.filterParams as { filters: { filterParams: { values: (p: unknown) => void } }[] }).filters[1].filterParams;
    const regionFilter = { filterType: 'text', type: 'equals', filter: 'EMEA' };
    const deskFilter = { filterType: 'text', type: 'equals', filter: 'FX' };
    setParams.values({ success: vi.fn(), api: { getFilterModel: () => ({ region: regionFilter, desk: deskFilter }) } });
    await flush();
    // The grid's own filter on 'region' is left out here, the external one kept by includeOwnFilter.
    expect(getValues).toHaveBeenCalledWith('trades', {
      column: 'region',
      filter: { type: 'and', filters: [external, { type: 'condition', column: 'desk', operator: 'equalTo', value: 'FX' }] },
      includeOwnFilter: true,
      quickSearch: null,
      limit: 2000,
    });
  });

  it('merges overrides last', () => {
    const d = byKey(toColumnDefs(tradesSchema, { overrides: { side: { width: 90, filter: false } } }));
    expect(d.side).toMatchObject({ width: 90, filter: false, headerName: 'side' });
  });
});
