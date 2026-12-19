import Link from 'next/link';
import { BLAZOR_URL } from '@/lib/api';
import { exampleAt, type Example } from '@/lib/examples';

/** The title of an example, how its grid reads its data, what else it shows, and where its source is. */
export function ExampleHeader({ path }: { path: string }) {
  const example = exampleAt(path);
  return example ? <ExampleSummary example={example} /> : null;
}

function ExampleSummary({ example }: { example: Example }) {
  return (
    <header className="example-header">
      <p className="example-crumbs">
        <Link href="/">Examples</Link> / <span className="data-access">{example.dataAccess}</span> {example.title}
      </p>
      <p className="grid-desc">
        {example.dataAccessDetail} Also shows {example.features.join(' · ')}.
      </p>
      <p className="example-meta">
        Grid <code>{example.gridId}</code> · Source{' '}
        {example.sources.map((source, i) => (
          <span key={source}>
            {i > 0 && ', '}
            <code>{source.split('/').pop()}</code>
          </span>
        ))}
        {BLAZOR_URL && (
          <>
            {' '}
            · <a href={`${BLAZOR_URL}${example.path}`}>Blazor version ↗</a>
          </>
        )}
      </p>
    </header>
  );
}
