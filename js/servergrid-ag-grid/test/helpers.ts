import { vi } from 'vitest';
import type { ServerGridClient } from '../src';

export function mockClient(over: Partial<ServerGridClient> = {}): ServerGridClient {
  return {
    baseUrl: '/api/grids',
    listGrids: vi.fn(async () => []),
    getSchema: vi.fn(async () => {
      throw new Error('not mocked');
    }),
    getRows: vi.fn(async () => ({ rows: [], rowCount: 0 })),
    getValues: vi.fn(async () => ({ values: [], hasBlanks: false, truncated: false })),
    ...over,
  };
}

export const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
