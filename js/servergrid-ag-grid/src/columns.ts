import type {
  ColDef,
  ColGroupDef,
  ICellRendererComp,
  ICellRendererParams,
  IMultiFilterParams,
  ISetFilterParams,
  SetFilterValuesFuncParams,
  ValueFormatterParams,
} from 'ag-grid-community';
import type { ServerGridClient } from './client';
import { createFormatter, type ValueFormatter } from './format';
import { toGridFilter } from './mapping';
import { allOf, capabilitiesOf, type GridAggFunc, type GridColumn, type GridFilter, type GridSchema, type GridValue } from './protocol';

export interface ToColumnDefsOptions {
  /** Needed for server-backed set filter values. Without it, set filters are omitted (except enum lists). */
  client?: ServerGridClient;
  gridId?: string;
  /** Current filter for value-list requests. Defaults to `toGridFilter(api.getFilterModel())`. */
  getFilter?: () => GridFilter | null | undefined;
  /** Filter set outside the grid, ANDed with the grid's own for value-list requests. */
  getExternalFilter?: () => GridFilter | null | undefined;
  /** Current quick-search text for value-list requests. */
  getQuickSearch?: () => string | null | undefined;
  /** Per-column overrides, merged last. */
  overrides?: Record<string, Partial<ColDef>>;
  /** Locale for number formats (default 'en-US'). */
  locale?: string;
  /**
   * Cell renderer for link columns, given `linkTemplate` in its params (fill it with `fillLink`). Default
   * `LinkCellRenderer`, a plain anchor.
   */
  linkCellRenderer?: ColDef['cellRenderer'];
  /** Max values requested for a set filter. Default 2000. */
  valuesLimit?: number;
  /**
   * Called when a set filter's value list fails to load (the list then shows no values). Without it the error is
   * logged with `console.error`.
   */
  onValuesError?: (error: unknown, column: string) => void;
}

const TEXT_OPTIONS = ['contains', 'notContains', 'equals', 'notEqual', 'startsWith', 'endsWith', 'blank', 'notBlank'];
const ORDERED_OPTIONS = ['equals', 'notEqual', 'lessThan', 'lessThanOrEqual', 'greaterThan', 'greaterThanOrEqual', 'inRange'];
const DISCRETE_OPTIONS = ['equals', 'notEqual'];
const BLANK_OPTIONS = ['blank', 'notBlank'];

/** Default display pattern for dateTime columns without a format. */
export const DEFAULT_DATETIME_FORMAT = 'yyyy-MM-dd HH:mm:ss';

/** AG Grid `cellDataType` for a protocol data type. */
export function toCellDataType(column: GridColumn): ColDef['cellDataType'] {
  switch (column.dataType) {
    case 'text':
    case 'enum':
      return 'text';
    case 'number':
      return 'number';
    case 'date':
      return 'dateString';
    case 'dateTime':
      return 'dateTimeString';
    case 'boolean':
      return 'boolean';
    default:
      return false;
  }
}

/** Builds AG Grid column definitions from a ServerGrid schema. Auxiliary columns (values for links) get none. */
export function toColumnDefs(schema: GridSchema, options: ToColumnDefsOptions = {}): ColDef[] {
  return schema.columns.filter((column) => !column.auxiliary).map((column) => toColumnDef(schema, column, options));
}

/**
 * Fills a link template's `{key}` placeholders from row data (URL-encoded). Undefined when there is no row data or
 * a value is missing, so the cell renders as plain text.
 */
export function fillLink(template: string, data: Record<string, unknown> | null | undefined): string | undefined {
  if (!data) return undefined;
  let missing = false;
  const href = template.replace(/\{([^{}]+)\}/g, (_match, key: string) => {
    const value = data[key];
    if (value == null || value === '') {
      missing = true;
      return '';
    }
    return encodeURIComponent(String(value));
  });
  return missing ? undefined : href;
}

/** Parameters of {@link LinkCellRenderer}. */
export interface LinkCellRendererParams extends ICellRendererParams {
  linkTemplate: string;
}

/**
 * Renders a link column's cells as anchors (group rows stay plain text). A plain JavaScript component, so it works
 * with AG Grid in any framework, React included. Style it with the `sg-link` class.
 */
export class LinkCellRenderer implements ICellRendererComp {
  private gui!: HTMLElement;

  init(params: LinkCellRendererParams): void {
    this.gui = document.createElement('span');
    this.render(params);
  }

  getGui(): HTMLElement {
    return this.gui;
  }

  refresh(params: LinkCellRendererParams): boolean {
    this.render(params);
    return true;
  }

  private render(params: LinkCellRendererParams): void {
    const text = params.valueFormatted ?? (params.value == null ? '' : String(params.value));
    const href = params.node?.group ? undefined : fillLink(params.linkTemplate, params.data);
    this.gui.replaceChildren();
    if (!href) {
      this.gui.textContent = text;
      return;
    }
    const anchor = document.createElement('a');
    anchor.className = 'sg-link';
    anchor.href = href;
    anchor.textContent = text;
    this.gui.appendChild(anchor);
  }
}

export function toColumnDef(schema: GridSchema, column: GridColumn, options: ToColumnDefsOptions = {}): ColDef {
  const caps = capabilitiesOf(schema);
  const aggFuncs = column.aggFuncs ?? [];
  const formatter = columnFormatter(column, options.locale);

  const def: ColDef = {
    colId: column.key,
    field: column.key,
    headerName: column.header ?? column.key,
    cellDataType: toCellDataType(column),
    sortable: column.sortable ?? true,
    hide: column.hidden ?? false,
    enablePivot: false,
  };
  if (column.width != null) def.width = column.width;
  if (column.pinned) def.pinned = column.pinned;
  if (formatter) def.valueFormatter = (params: ValueFormatterParams) => formatter(params.value);
  if (column.link) {
    def.cellRenderer = options.linkCellRenderer ?? LinkCellRenderer;
    def.cellRendererParams = { linkTemplate: column.link };
  }
  if (column.groupable && caps.grouping) def.enableRowGroup = true;
  if (aggFuncs.length > 0 && caps.aggregation) {
    def.enableValue = true;
    def.allowedAggFuncs = [...aggFuncs];
    def.defaultAggFunc = defaultAggFunc(aggFuncs);
  }

  const filter = (column.filterable ?? true) ? filterFor(schema, column, options, formatter) : undefined;
  if (filter) Object.assign(def, filter);
  else def.filter = false;

  const override = options.overrides?.[column.key];
  return override ? { ...def, ...override } : def;
}

/**
 * Keeps columns within what the server supports, after the page has customised them: a schema column can be made
 * less capable (not sortable, no filter) but never more, and a column the schema does not have (an "Actions"
 * column, say) is display-only: not sortable, filterable, groupable or aggregatable, since the server has no such
 * column to run those on. Nested column groups are walked.
 */
export function narrowToSchema(defs: readonly (ColDef | ColGroupDef)[], schema: GridSchema): (ColDef | ColGroupDef)[] {
  const caps = capabilitiesOf(schema);
  const columns = new Map(schema.columns.filter((c) => !c.auxiliary).map((c) => [c.key, c]));
  const narrow = (def: ColDef | ColGroupDef): ColDef | ColGroupDef => {
    if ('children' in def) return { ...def, children: def.children.map(narrow) };
    const column = columns.get(def.colId ?? def.field ?? '');
    const out: ColDef = { ...def };
    if (!column) {
      return Object.assign(out, { sortable: false, filter: false, enableRowGroup: false, enableValue: false, enablePivot: false });
    }
    if (column.sortable === false) out.sortable = false;
    if (column.filterable === false) out.filter = false;
    if (!(column.groupable && caps.grouping)) out.enableRowGroup = false;
    const aggFuncs = caps.aggregation ? (column.aggFuncs ?? []) : [];
    if (aggFuncs.length === 0) out.enableValue = false;
    else if (Array.isArray(out.allowedAggFuncs))
      out.allowedAggFuncs = out.allowedAggFuncs.filter((f) => aggFuncs.includes(f as GridAggFunc));
    out.enablePivot = false;
    return out;
  };
  return defs.map(narrow);
}

function defaultAggFunc(funcs: readonly GridAggFunc[]): GridAggFunc {
  return funcs.includes('sum') ? 'sum' : funcs[0];
}

function columnFormatter(column: GridColumn, locale?: string): ValueFormatter | undefined {
  const format = column.format ?? (column.dataType === 'dateTime' ? DEFAULT_DATETIME_FORMAT : undefined);
  return createFormatter(format, { dataType: column.dataType, locale });
}

type FilterPart = Pick<ColDef, 'filter' | 'filterParams'>;

function filterFor(
  schema: GridSchema,
  column: GridColumn,
  options: ToColumnDefsOptions,
  formatter: ValueFormatter | undefined,
): FilterPart | undefined {
  const caps = capabilitiesOf(schema);
  const nullable = column.nullable ?? false;
  const withBlanks = (ops: string[]) => (nullable ? [...ops, ...BLANK_OPTIONS] : ops);
  const serverValues = caps.valueLists && !!options.client && !!options.gridId;
  const setFilter = () => setFilterParams(column, options, formatter);

  const condition = (filter: string, filterOptions: string[], extra: Record<string, unknown> = {}) => ({
    filter,
    filterParams: { filterOptions, defaultOption: filterOptions[0], maxNumConditions: 2, ...extra },
  });

  const multi = (cond: { filter: string; filterParams: Record<string, unknown> }): FilterPart => {
    if (!serverValues) return cond;
    const params: IMultiFilterParams = {
      filters: [cond, { filter: 'agSetColumnFilter', filterParams: setFilter() }],
    };
    return { filter: 'agMultiColumnFilter', filterParams: params };
  };

  switch (column.dataType) {
    case 'text':
      return multi(condition('agTextColumnFilter', TEXT_OPTIONS));
    case 'number':
      return multi(condition('agNumberColumnFilter', withBlanks(ORDERED_OPTIONS), { inRangeInclusive: true }));
    case 'date':
      return multi(condition('agDateColumnFilter', withBlanks(ORDERED_OPTIONS), { inRangeInclusive: true }));
    case 'dateTime':
      // Date-only conditions: the server treats a date on a dateTime column as the whole day.
      return condition('agDateColumnFilter', withBlanks(ORDERED_OPTIONS), { inRangeInclusive: true, includeTime: false });
    case 'enum':
      if (caps.valueLists && column.enumValues?.length) return { filter: 'agSetColumnFilter', filterParams: setFilter() };
      return serverValues
        ? { filter: 'agSetColumnFilter', filterParams: setFilter() }
        : condition('agTextColumnFilter', withBlanks(DISCRETE_OPTIONS));
    case 'boolean':
      return serverValues
        ? { filter: 'agSetColumnFilter', filterParams: setFilter() }
        : condition('agTextColumnFilter', withBlanks(DISCRETE_OPTIONS));
    default:
      return nullable ? condition('agTextColumnFilter', BLANK_OPTIONS) : undefined;
  }
}

function setFilterParams(
  column: GridColumn,
  options: ToColumnDefsOptions,
  formatter: ValueFormatter | undefined,
): ISetFilterParams<any, GridValue> {
  const params: ISetFilterParams<any, GridValue> = {
    // The server is the source of truth for selection; keep the model when the value list changes.
    suppressClearModelOnRefreshValues: true,
  };
  if (formatter) params.valueFormatter = (p: ValueFormatterParams) => formatter(p.value);

  if (column.dataType === 'enum' && column.enumValues?.length) {
    params.values = column.nullable ? [...column.enumValues, null] : [...column.enumValues];
    params.suppressSorting = true;
    return params;
  }

  const { client, gridId } = options;
  if (!client || !gridId) return params;
  const limit = options.valuesLimit ?? 2000;

  params.refreshValuesOnOpen = true;
  params.values = (p: SetFilterValuesFuncParams<any, GridValue>) => {
    const external = options.getExternalFilter?.() ?? undefined;
    // The server leaves out the column's own filter (the list shows what the other filters leave). An external
    // filter on this column must stay, so drop the grid's own filter here and ask the server to keep the rest.
    const ownDroppedHere = !!external && !options.getFilter;
    let filter: GridFilter | undefined;
    try {
      if (options.getFilter) filter = options.getFilter() ?? undefined;
      else {
        const model = { ...(p.api.getFilterModel() ?? {}) };
        if (ownDroppedHere) delete model[column.key];
        filter = toGridFilter(model);
      }
    } catch {
      filter = undefined;
    }
    filter = allOf([external, filter]);
    const quickSearch = options.getQuickSearch?.()?.trim() || null;
    client
      .getValues(gridId, { column: column.key, filter, quickSearch, limit, ...(ownDroppedHere ? { includeOwnFilter: true } : {}) })
      .then((result) => p.success(result.hasBlanks ? [...result.values, null] : [...result.values]))
      .catch((error: unknown) => {
        p.success([]);
        if (options.onValuesError) options.onValuesError(error, column.key);
        else console.error(`[servergrid] Failed to load values for '${column.key}':`, error);
      });
  };
  return params;
}
