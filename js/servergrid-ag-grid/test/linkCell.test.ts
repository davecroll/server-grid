import type { CustomCellRendererProps } from 'ag-grid-react';
import { describe, expect, it } from 'vitest';
import { LinkCell } from '../src/react/LinkCell';
import type { GridLink } from '../src/react';

const cell = (props: Partial<CustomCellRendererProps>) =>
  LinkCell({
    linkTemplate: '/traders/{traderId}',
    renderLink: (link: GridLink) => JSON.stringify(link),
    ...(props as CustomCellRendererProps),
  });

describe('LinkCell', () => {
  it('passes the filled link, the sg-link class and the formatted text to renderLink', () => {
    expect(cell({ data: { traderId: 7 }, value: 'Ada', valueFormatted: 'ADA', node: { group: false } as never })).toBe(
      JSON.stringify({ href: '/traders/7', className: 'sg-link', children: 'ADA' }),
    );
  });

  it('renders plain text for group rows and rows without the link value', () => {
    expect(cell({ data: { traderId: 7 }, value: 'Ada', node: { group: true } as never })).toBe('Ada');
    expect(cell({ data: { traderId: null }, value: 'Ada', node: { group: false } as never })).toBe('Ada');
    expect(cell({ data: undefined, value: null, node: { group: false } as never })).toBe('');
  });
});
