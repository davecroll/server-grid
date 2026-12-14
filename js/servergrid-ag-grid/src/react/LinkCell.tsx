'use client';

import type { CustomCellRendererProps } from 'ag-grid-react';
import type { ReactNode } from 'react';
import { fillLink } from '../columns';

/** What `renderLink` is given for one link cell: spread it onto your router's link, e.g. `<Link {...link} />`. */
export interface GridLink {
  href: string;
  className: string;
  children: string;
}

/** Renders a link cell's anchor, e.g. with the router's link component for client-side navigation. */
export type RenderLink = (link: GridLink) => ReactNode;

export interface LinkCellProps extends CustomCellRendererProps {
  linkTemplate: string;
  renderLink: RenderLink;
}

/** React cell renderer for link columns: the cell's text through `renderLink` (group rows stay plain text). */
export function LinkCell({ linkTemplate, renderLink, node, data, value, valueFormatted }: LinkCellProps) {
  const text = valueFormatted ?? (value == null ? '' : String(value));
  const href = node?.group ? undefined : fillLink(linkTemplate, data);
  return href ? renderLink({ href, className: 'sg-link', children: text }) : text;
}
