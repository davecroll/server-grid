/**
 * The sample's examples, in both apps (the Blazor app lists the same ones in Examples.cs). Each is one page over one
 * of the registered grids. The main thing an example shows is how its grid reads its data; `features` lists what else
 * it shows off.
 */
export interface Example {
  /** The page, the same in both apps. */
  path: string;
  title: string;
  /** How the grid reads its data: the main thing the example shows. */
  dataAccess: 'EF Core' | 'Raw SQL' | 'GridAdapter';
  /** The builder call behind it, and what it does. */
  dataAccessDetail: string;
  /** What else the example shows off, as named in the README. */
  features: string[];
  gridId: string;
  /** The grid's definition and the page, from the repository root (the React page where there is one). */
  sources: string[];
}

export const EXAMPLES: Example[] = [
  {
    path: '/grids/trades',
    title: 'Trades',
    dataAccess: 'EF Core',
    dataAccessDetail: 'FromDbContext: LINQ over the entities and their navigations, translated to SQL.',
    features: [
      'column filters and value lists',
      'multi-sort',
      'grouping and aggregation',
      'quick search by trigram similarity (typos allowed)',
      'links to trader pages',
      'memory cache (Grids:MemoryCache)',
    ],
    gridId: 'trades',
    sources: ['samples/ServerGrid.Sample.Api/Grids/TradesGrid.cs'],
  },
  {
    path: '/examples/page-filters',
    title: 'Page filters and a search box placed by the page',
    dataAccess: 'EF Core',
    dataAccessDetail: 'FromDbContext: the trades grid, narrowed by the page.',
    features: [
      'page filters (externalFilter): desk, date, open trades only',
      'the grid’s search box placed among them (GridSearch)',
      'a toolbar laid out and restyled by the page',
      'a page-only Details column',
    ],
    gridId: 'trades',
    sources: [
      'samples/sample-web/app/examples/page-filters/PageFiltersExample.tsx',
      'samples/ServerGrid.Sample.Api/Grids/TradesGrid.cs',
    ],
  },
  {
    path: '/examples/row-extras',
    title: 'Workflow actions on each row',
    dataAccess: 'EF Core',
    dataAccessDetail: 'FromDbContext over open trades, never cached.',
    features: [
      'row extras (Enrich): actions from a workflow service outside the database',
      'action buttons in a page-only column',
      'refresh after an action',
    ],
    gridId: 'trade-queue',
    sources: [
      'samples/sample-web/app/examples/row-extras/RowExtrasExample.tsx',
      'samples/ServerGrid.Sample.Api/Grids/TradeQueueGrid.cs',
      'samples/ServerGrid.Sample.Api/Data/TradeWorkflow.cs',
    ],
  },
  {
    path: '/grids/trades-sql',
    title: 'Trades over raw SQL',
    dataAccess: 'Raw SQL',
    dataAccessDetail: 'FromSql: one hand-written query through ADO.NET; filters, sorts, paging and grouping are added around it.',
    features: ['the same columns and behaviour as the EF Core grid', 'trigram search written in SQL', 'memory cache (Grids:MemoryCache)'],
    gridId: 'trades-sql',
    sources: ['samples/ServerGrid.Sample.Api/Grids/TradesSqlGrid.cs'],
  },
  {
    path: '/grids/traders',
    title: 'Traders from a service method',
    dataAccess: 'GridAdapter',
    dataAccessDetail: 'An adapter over an existing service method: filters, sort and paging become its criteria object.',
    features: [
      'capabilities: only what the service supports (no grouping or value lists)',
      'quick search by the service',
      'a typed Blazor page (TradersPage.razor)',
    ],
    gridId: 'traders',
    sources: ['samples/ServerGrid.Sample.Api/Grids/TradersGrid.cs'],
  },
];

export const exampleAt = (path: string) => EXAMPLES.find((example) => example.path === path);
