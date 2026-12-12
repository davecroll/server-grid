import type { GridColumn, GridSchema } from '../src';

const base = { sortable: true, filterable: true, groupable: false, quickSearch: false, nullable: false } as const;

const col = (c: Partial<GridColumn> & Pick<GridColumn, 'key' | 'dataType'>): GridColumn => ({ ...base, header: c.key, ...c });

/** The sample Trade schema from docs/PROTOCOL.md. */
export const tradesSchema: GridSchema = {
  id: 'trades',
  title: 'Trades',
  rowKey: 'id',
  capabilities: { grouping: true, aggregation: true, valueLists: true, quickSearch: true },
  columns: [
    col({ key: 'id', header: 'Trade #', dataType: 'number', pinned: 'left', format: 'D', width: 110 }),
    col({ key: 'tradeDate', header: 'Trade Date', dataType: 'date', groupable: true, format: 'yyyy-MM-dd' }),
    col({ key: 'bookedAt', header: 'Booked At', dataType: 'dateTime', format: 'yyyy-MM-dd HH:mm' }),
    col({ key: 'trader', dataType: 'text', groupable: true, quickSearch: true, link: '/traders/{traderId}' }),
    col({ key: 'desk', dataType: 'text', groupable: true, quickSearch: true }),
    col({ key: 'region', dataType: 'text', groupable: true }),
    col({ key: 'counterparty', dataType: 'text', groupable: true, quickSearch: true }),
    col({ key: 'ticker', dataType: 'text', groupable: true, quickSearch: true }),
    col({ key: 'instrument', dataType: 'text', quickSearch: true }),
    col({ key: 'currency', dataType: 'text', groupable: true }),
    col({ key: 'side', dataType: 'enum', enumValues: ['Buy', 'Sell'], groupable: true }),
    col({
      key: 'status',
      dataType: 'enum',
      enumValues: ['New', 'Pending', 'Confirmed', 'Settled', 'Cancelled', 'Failed'],
      groupable: true,
    }),
    col({ key: 'quantity', dataType: 'number', format: 'N0', aggFuncs: ['sum', 'avg', 'min', 'max'] }),
    col({ key: 'price', dataType: 'number', format: 'N2', aggFuncs: ['avg', 'min', 'max'] }),
    col({ key: 'notional', dataType: 'number', format: 'N2', aggFuncs: ['sum', 'avg', 'min', 'max'] }),
    col({ key: 'isSettled', dataType: 'boolean', groupable: true }),
    col({ key: 'commission', dataType: 'number', nullable: true, format: 'N2', aggFuncs: ['sum', 'avg', 'min', 'max'] }),
    col({ key: 'notes', dataType: 'text', nullable: true }),
    col({ key: 'traderId', dataType: 'number', auxiliary: true, hidden: true, sortable: false, filterable: false }),
  ],
};
