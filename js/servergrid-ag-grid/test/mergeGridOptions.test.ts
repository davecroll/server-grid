import type { GridOptions } from 'ag-grid-community';
import { describe, expect, it, vi } from 'vitest';
import { mergeGridOptions } from '../src/react/mergeGridOptions';

const limits = { maxBlockSize: 1000 };

describe('mergeGridOptions', () => {
  it('runs the app’s event handlers after the hook’s instead of replacing them', () => {
    const calls: string[] = [];
    const ours: GridOptions = { onGridReady: () => calls.push('hook') };
    const merged = mergeGridOptions(ours, { onGridReady: () => calls.push('app'), onCellClicked: () => calls.push('click') }, limits);
    merged.onGridReady!({} as never);
    merged.onCellClicked!({} as never);
    expect(calls).toEqual(['hook', 'app', 'click']);
  });

  it('merges defaultColDef and autoGroupColumnDef and replaces other options', () => {
    const ours: GridOptions = { defaultColDef: { minWidth: 80, resizable: true }, autoGroupColumnDef: { headerName: 'Group' }, rowGroupPanelShow: 'always' };
    const merged = mergeGridOptions(ours, { defaultColDef: { minWidth: 120 }, autoGroupColumnDef: { minWidth: 300 }, rowGroupPanelShow: 'never' }, limits);
    expect(merged.defaultColDef).toEqual({ minWidth: 120, resizable: true });
    expect(merged.autoGroupColumnDef).toEqual({ headerName: 'Group', minWidth: 300 });
    expect(merged.rowGroupPanelShow).toBe('never');
  });

  it('ignores the options the hook owns, with a warning', () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    const datasource = { getRows: () => {} };
    const merged = mergeGridOptions(
      { rowModelType: 'serverSide', serverSideDatasource: datasource, columnDefs: [{ field: 'id' }] },
      { columnDefs: [{ field: 'other' }], rowModelType: 'clientSide' } as never,
      limits,
    );
    expect(merged.rowModelType).toBe('serverSide');
    expect(merged.serverSideDatasource).toBe(datasource);
    expect(merged.columnDefs).toEqual([{ field: 'id' }]);
    expect(warn).toHaveBeenCalledWith(expect.stringContaining('columnOverrides'));
    warn.mockRestore();
  });

  it('caps the block size at the grid’s limit', () => {
    expect(mergeGridOptions({ cacheBlockSize: 100 }, { cacheBlockSize: 5000 }, { maxBlockSize: 250 }).cacheBlockSize).toBe(250);
    expect(mergeGridOptions({ cacheBlockSize: 100 }, undefined, { maxBlockSize: 50 }).cacheBlockSize).toBe(50);
    expect(mergeGridOptions({ cacheBlockSize: 100 }, { cacheBlockSize: 200 }, limits).cacheBlockSize).toBe(200);
  });
});
