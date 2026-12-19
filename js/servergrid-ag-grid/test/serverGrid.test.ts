import { createElement, Fragment } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import type { UseServerGridOptions } from '../src/react';
import {
  GridClearFilters,
  GridSearch,
  GridStatus,
  ServerGrid,
  serverGridCss,
  useGridSearch,
  useServerGrid,
  type ServerGridViewProps,
} from '../src/react';
import { tradesSchema } from './tradesSchema';

const options: UseServerGridOptions = { gridId: 'trades', initialSchema: tradesSchema };
const render = (props: ServerGridViewProps & Partial<UseServerGridOptions> = {}) =>
  renderToStaticMarkup(createElement(ServerGrid, { ...options, ...props }));
const inputs = (html: string) => html.match(/<input[^>]*>/g) ?? [];

describe('ServerGrid toolbar', () => {
  it('has a search box in its default toolbar, showing the text the page keeps', () => {
    const html = render({ quickSearch: 'smith', onQuickSearchChange: () => {} });
    expect(inputs(html)).toHaveLength(1);
    expect(inputs(html)[0]).toMatch(/class="sg-search"/);
    expect(inputs(html)[0]).toMatch(/value="smith"/);
  });

  it('takes a toolbar of the page’s own, made of the same parts', () => {
    const html = render({
      toolbar: (grid) => createElement(Fragment, null, createElement(GridStatus, { grid }), createElement(GridClearFilters, { grid }, 'Reset')),
    });
    expect(inputs(html)).toHaveLength(0);
    expect(html).toContain('<div class="sg-toolbar"><span class="sg-status"></span><button type="button" class="sg-clear" disabled="">Reset</button></div>');
    expect(render({ toolbar: false })).not.toContain('sg-toolbar"');
  });

  it('lets a page place the parts anywhere, given the grid from useServerGrid', () => {
    function Page() {
      const grid = useServerGrid({ ...options, quickSearch: 'ada' });
      const own = useGridSearch(grid, { placeholder: 'Find a trader' });
      return createElement(
        'div',
        null,
        createElement(GridSearch, { grid, className: 'mine', placeholder: 'Search trades' }),
        createElement('input', { ...own.inputProps, className: 'own' }),
        createElement(ServerGrid, { grid, toolbar: false }),
      );
    }
    const [part, own] = inputs(renderToStaticMarkup(createElement(Page)));
    expect(part).toMatch(/class="sg-search mine"/);
    expect(part).toMatch(/placeholder="Search trades"/);
    expect(part).toMatch(/value="ada"/);
    expect(own).toMatch(/type="search"/);
    expect(own).toMatch(/placeholder="Find a trader"/);
    expect(own).toMatch(/aria-label="Find a trader"/);
    expect(own).toMatch(/value="ada"/);
  });

  it('shows no search box for a grid without quick search', () => {
    const noSearch = { ...tradesSchema, capabilities: { ...tradesSchema.capabilities!, quickSearch: false } };
    expect(inputs(render({ initialSchema: noSearch }))).toHaveLength(0);
  });

  it('styles through classes with no specificity, and none at all when unstyled', () => {
    expect(render()).toContain('<style>');
    expect(render({ unstyled: true })).not.toContain('<style>');
    expect(render({ className: 'mine' })).toMatch(/class="sg-server-grid mine"/);
    expect(inputs(render())[0]).not.toMatch(/style=/);
    // Every rule is wrapped in :where(), so any rule of the page's own wins.
    const selectors = serverGridCss.split('}').map((rule) => rule.split('{')[0].trim()).filter(Boolean);
    expect(selectors.length).toBeGreaterThan(5);
    for (const selector of selectors) expect(selector).toMatch(/^:where\(.*\)$/);
  });
});
