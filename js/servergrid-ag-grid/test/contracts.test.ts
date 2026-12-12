import { readdirSync, readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';
import { toGridQuery, type ServerSideRowsRequest } from '../src';

const fixturesDir = join(dirname(fileURLToPath(import.meta.url)), '../../../contracts/fixtures');
const files = readdirSync(fixturesDir).filter((f) => f.endsWith('.json')).sort();

interface Fixture {
  description: string;
  agGridRequest: ServerSideRowsRequest;
  query: unknown;
}

describe('contract fixtures', () => {
  it('has fixtures', () => {
    expect(files.length).toBeGreaterThanOrEqual(8);
  });

  it.each(files)('%s', (file) => {
    const fixture = JSON.parse(readFileSync(join(fixturesDir, file), 'utf8')) as Fixture;
    expect(Object.keys(fixture).sort()).toEqual(['agGridRequest', 'description', 'query']);
    const query = toGridQuery(fixture.agGridRequest);
    // Compare the wire JSON exactly (no stray undefined/empty properties).
    expect(JSON.parse(JSON.stringify(query))).toStrictEqual(fixture.query);
  });
});
