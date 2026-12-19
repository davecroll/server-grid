import Link from 'next/link';
import { API_URL, BLAZOR_URL } from '@/lib/api';
import { EXAMPLES } from '@/lib/examples';

/** The examples: one page each, led by how its grid reads its data. */
export default function HomePage() {
  return (
    <div className="page">
      <h1>ServerGrid examples</h1>
      <p className="lead">
        Grids defined once in .NET and shown with AG Grid (this app) or Blazor. Every request goes to the ASP.NET API at{' '}
        <code>{API_URL}</code> through this app&apos;s <code>/api/grids</code> proxy. The data is generated trades in
        Postgres.
      </p>

      <ul className="grid-list">
        {EXAMPLES.map((example) => (
          <li key={example.path} className="grid-card">
            <div className="grid-card-head">
              <span className="data-access">{example.dataAccess}</span>
              <Link href={example.path} className="grid-card-title">
                {example.title}
              </Link>
              <code className="grid-id">{example.gridId}</code>
            </div>
            <p className="grid-card-desc">{example.dataAccessDetail}</p>
            <p className="grid-card-uses">Also shows {example.features.join(' · ')}</p>
            <div className="grid-card-links">
              <Link href={example.path}>AG Grid →</Link>
              {BLAZOR_URL && <a href={`${BLAZOR_URL}${example.path}`}>Blazor ↗</a>}
            </div>
          </li>
        ))}
      </ul>
    </div>
  );
}
