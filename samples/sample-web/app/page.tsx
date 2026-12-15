import Link from 'next/link';
import { API_URL, BLAZOR_URL, gridPagePath, listGrids, SAMPLE_GRIDS } from '@/lib/api';

export default async function HomePage() {
  const grids = await listGrids();

  return (
    <div className="page">
      <h1>Grids</h1>
      <p className="lead">
        Each grid is served by the ASP.NET API at <code>{API_URL}</code>. The browser talks to it through this app&apos;s{' '}
        <code>/api/grids</code> proxy.
      </p>

      <p>
        <Link href="/blotter">Desk blotter →</Link> The trades grid narrowed by the page&apos;s own controls (desk, date,
        open trades only), with a page-only Details column.
      </p>
      <p>
        <Link href="/queue">Trade queue →</Link> Open trades with workflow buttons computed by a service outside the
        database, for each page of rows.
      </p>

      {!grids.ok ? (
        <div className="error-box" role="alert">
          <strong>Could not load the grid list.</strong>
          <p>{grids.message}</p>
        </div>
      ) : grids.data.length === 0 ? (
        <p className="muted">The API has no grids registered.</p>
      ) : (
        <ul className="grid-list">
          {grids.data.map((grid) => (
            <li key={grid.id} className="grid-card">
              <div className="grid-card-head">
                <Link href={gridPagePath(grid.id)} className="grid-card-title">
                  {grid.title ?? grid.id}
                </Link>
                <code className="grid-id">{grid.id}</code>
              </div>
              {SAMPLE_GRIDS[grid.id] && <p className="grid-card-desc">{SAMPLE_GRIDS[grid.id]}</p>}
              <div className="grid-card-links">
                <Link href={gridPagePath(grid.id)}>Open with AG Grid →</Link>
                {BLAZOR_URL && (
                  <a href={`${BLAZOR_URL}${gridPagePath(grid.id)}`} target="_blank" rel="noreferrer">
                    Blazor version ↗
                  </a>
                )}
              </div>
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
