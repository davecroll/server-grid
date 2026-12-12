import { describe, expect, it } from 'vitest';
import { allOf, anyOf, toDateOperand, toGridFilter, toGridQuery, type ServerSideRowsRequest } from '../src';

const request = (over: Partial<ServerSideRowsRequest> = {}): ServerSideRowsRequest => ({
  startRow: 0,
  endRow: 100,
  rowGroupCols: [],
  valueCols: [],
  groupKeys: [],
  sortModel: [],
  filterModel: {},
  ...over,
});

describe('toGridQuery', () => {
  it('passes rows through and omits empty parts', () => {
    expect(toGridQuery(request({ startRow: 300, endRow: 400 }))).toStrictEqual({ startRow: 300, endRow: 400 });
  });

  it('defaults undefined start/end to a capped block', () => {
    expect(toGridQuery(request({ startRow: undefined, endRow: undefined }))).toStrictEqual({ startRow: 0, endRow: 1000 });
  });

  it('adds trimmed quick search and drops blank quick search', () => {
    expect(toGridQuery(request(), { quickSearch: '  apple ' }).quickSearch).toBe('apple');
    expect(toGridQuery(request(), { quickSearch: '   ' })).not.toHaveProperty('quickSearch');
  });

  it('uses field, falling back to id, for group and value columns', () => {
    const q = toGridQuery(
      request({
        rowGroupCols: [{ id: 'regionCol', displayName: 'Region', field: 'region' }, { id: 'desk', displayName: 'Desk' }],
        valueCols: [{ id: 'n', displayName: 'Notional', field: 'notional', aggFunc: 'sum' }],
      }),
    );
    expect(q.groupBy).toEqual(['region', 'desk']);
    expect(q.aggregates).toEqual([{ column: 'notional', func: 'sum' }]);
  });

  it('ignores unsupported aggregation functions', () => {
    const q = toGridQuery(request({ valueCols: [{ id: 'x', displayName: 'X', aggFunc: 'first' }, { id: 'y', displayName: 'Y' }] }));
    expect(q).not.toHaveProperty('aggregates');
  });

  it('normalises blank group keys to null and keeps raw values', () => {
    const q = toGridQuery(request({ groupKeys: ['', null as unknown as string, 'EMEA', true as unknown as string] }));
    expect(q.groupKeys).toEqual([null, null, 'EMEA', true]);
  });

  it('expands the auto group column sort to every group column', () => {
    const q = toGridQuery(
      request({
        rowGroupCols: [{ id: 'region', displayName: 'Region', field: 'region' }, { id: 'desk', displayName: 'Desk', field: 'desk' }],
        sortModel: [{ colId: 'ag-Grid-AutoColumn', sort: 'asc' }, { colId: 'region', sort: 'desc' }],
      }),
    );
    // duplicates keep the first direction
    expect(q.sort).toEqual([{ column: 'region', direction: 'asc' }, { column: 'desk', direction: 'asc' }]);
  });

  it('maps a per-level auto group column (multipleColumns display) to its own group column', () => {
    const q = toGridQuery(
      request({
        rowGroupCols: [{ id: 'region', displayName: 'Region', field: 'region' }, { id: 'desk', displayName: 'Desk', field: 'desk' }],
        sortModel: [{ colId: 'ag-Grid-AutoColumn-desk', sort: 'desc' }],
      }),
    );
    expect(q.sort).toEqual([{ column: 'desk', direction: 'desc' }]);
  });
});

describe('toGridFilter', () => {
  it('returns undefined for empty or missing models', () => {
    expect(toGridFilter(undefined)).toBeUndefined();
    expect(toGridFilter(null)).toBeUndefined();
    expect(toGridFilter({})).toBeUndefined();
    expect(toGridFilter({ a: null })).toBeUndefined();
  });

  it.each([
    ['equals', 'equalTo'],
    ['notEqual', 'notEqualTo'],
    ['contains', 'contains'],
    ['notContains', 'notContains'],
    ['startsWith', 'startsWith'],
    ['endsWith', 'endsWith'],
    ['lessThan', 'lessThan'],
    ['lessThanOrEqual', 'lessThanOrEqual'],
    ['greaterThan', 'greaterThan'],
    ['greaterThanOrEqual', 'greaterThanOrEqual'],
  ])('maps %s to %s', (type, operator) => {
    expect(toGridFilter({ c: { filterType: 'text', type, filter: 'v' } })).toStrictEqual({
      type: 'condition',
      column: 'c',
      operator,
      value: 'v',
    });
  });

  it('maps blank and notBlank without operands', () => {
    expect(toGridFilter({ c: { filterType: 'number', type: 'blank' } })).toStrictEqual({ type: 'condition', column: 'c', operator: 'isEmpty' });
    expect(toGridFilter({ c: { filterType: 'date', type: 'notBlank', dateFrom: null } })).toStrictEqual({
      type: 'condition',
      column: 'c',
      operator: 'isNotEmpty',
    });
  });

  it('maps inRange with both operands and drops it when one is missing', () => {
    expect(toGridFilter({ n: { filterType: 'number', type: 'inRange', filter: 1, filterTo: 2 } })).toStrictEqual({
      type: 'condition',
      column: 'n',
      operator: 'between',
      value: 1,
      value2: 2,
    });
    expect(toGridFilter({ n: { filterType: 'number', type: 'inRange', filter: 1, filterTo: null } })).toBeUndefined();
  });

  it('keeps zero as an operand', () => {
    expect(toGridFilter({ n: { filterType: 'number', type: 'equals', filter: 0 } })).toMatchObject({ value: 0 });
  });

  it('drops conditions missing an operand', () => {
    expect(toGridFilter({ t: { filterType: 'text', type: 'contains', filter: '' } })).toBeUndefined();
    expect(toGridFilter({ d: { filterType: 'date', type: 'equals', dateFrom: null } })).toBeUndefined();
  });

  it('truncates date filter values to YYYY-MM-DD', () => {
    expect(toGridFilter({ d: { filterType: 'date', type: 'lessThan', dateFrom: '2024-05-24 13:45:00' } })).toMatchObject({ value: '2024-05-24' });
    expect(toDateOperand('2024-05-24T00:00:00')).toBe('2024-05-24');
    expect(toDateOperand('2024-05-24')).toBe('2024-05-24');
  });

  it('maps combined models, inheriting the parent filterType', () => {
    expect(
      toGridFilter({
        d: {
          filterType: 'date',
          operator: 'OR',
          conditions: [
            { type: 'equals', dateFrom: '2024-01-01 00:00:00' },
            { type: 'greaterThan', dateFrom: '2024-06-01 00:00:00' },
          ],
        },
      }),
    ).toStrictEqual({
      type: 'or',
      filters: [
        { type: 'condition', column: 'd', operator: 'equalTo', value: '2024-01-01' },
        { type: 'condition', column: 'd', operator: 'greaterThan', value: '2024-06-01' },
      ],
    });
  });

  it('collapses a combined model with one valid condition', () => {
    expect(
      toGridFilter({ t: { filterType: 'text', operator: 'AND', conditions: [{ filterType: 'text', type: 'contains', filter: 'a' }, { filterType: 'text', type: 'contains' }] } }),
    ).toStrictEqual({ type: 'condition', column: 't', operator: 'contains', value: 'a' });
  });

  it('maps set filters, keeping null as blanks (and an empty selection as matching nothing)', () => {
    expect(toGridFilter({ s: { filterType: 'set', values: ['a', null] } })).toStrictEqual({ type: 'set', column: 's', values: ['a', null] });
    expect(toGridFilter({ s: { filterType: 'set', values: [] } })).toStrictEqual({ type: 'set', column: 's', values: [] });
  });

  it('maps multi filters to the AND of non-null sub-models', () => {
    expect(toGridFilter({ m: { filterType: 'multi', filterModels: [null, null] } })).toBeUndefined();
    expect(toGridFilter({ m: { filterType: 'multi', filterModels: [null, { filterType: 'set', values: ['x'] }] } })).toStrictEqual({
      type: 'set',
      column: 'm',
      values: ['x'],
    });
  });

  it('ignores Advanced Filter models', () => {
    expect(toGridFilter({ filterType: 'join', type: 'AND', conditions: [] })).toBeUndefined();
  });
});

describe('allOf / anyOf', () => {
  const c = (column: string) => ({ type: 'condition' as const, column, operator: 'isEmpty' as const });
  it('mirrors GridFilter.All / Any', () => {
    expect(allOf([])).toBeUndefined();
    expect(allOf([null, c('a')])).toStrictEqual(c('a'));
    expect(allOf([allOf([c('a'), c('b')]), c('c')])).toStrictEqual({ type: 'and', filters: [c('a'), c('b'), c('c')] });
    expect(anyOf([anyOf([c('a'), c('b')]), c('c')])).toStrictEqual({ type: 'or', filters: [c('a'), c('b'), c('c')] });
    expect(allOf([anyOf([c('a'), c('b')]), c('c')])).toStrictEqual({ type: 'and', filters: [{ type: 'or', filters: [c('a'), c('b')] }, c('c')] });
  });
});
