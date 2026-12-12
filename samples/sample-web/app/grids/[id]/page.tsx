import Link from 'next/link';
import { BLAZOR_URL, getSchema, listGrids, SAMPLE_GRIDS } from '@/lib/api';
import { GridView } from './GridView';

export default async function GridPage({ params }: { params: Promise<{ id: string }> }) {
  const { id } = await params;
  const [schema, grids] = await Promise.all([getSchema(id), listGrids()]);
  const others = grids.ok ? grids.data : Object.keys(SAMPLE_GRIDS).map((gridId) => ({ id: gridId, title: gridId }));

  return (
    <div className="grid-page">
      <nav className="grid-nav" aria-label="Grids">
        {others.map((g) => (
          <Link key={g.id} href={`/grids/${encodeURIComponent(g.id)}`} className={g.id === id ? 'active' : undefined}>
            {g.title ?? g.id} <code>{g.id}</code>
          </Link>
        ))}
        {BLAZOR_URL && (
          <a className="blazor-link" href={`${BLAZOR_URL}/grids/${encodeURIComponent(id)}`} target="_blank" rel="noreferrer">
            Blazor version ↗
          </a>
        )}
      </nav>
      {SAMPLE_GRIDS[id] && <p className="grid-desc">{SAMPLE_GRIDS[id]}</p>}

      {schema.ok ? (
        <GridView key={id} gridId={id} initialSchema={schema.data} />
      ) : (
        <div className="error-box" role="alert">
          <strong>{schema.status === 404 ? `There is no grid called '${id}'.` : `Could not load grid '${id}'.`}</strong>
          <p>{schema.message}</p>
        </div>
      )}
    </div>
  );
}
