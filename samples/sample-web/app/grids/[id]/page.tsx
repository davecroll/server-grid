import Link from 'next/link';
import { getSchema } from '@/lib/api';
import { exampleAt } from '@/lib/examples';
import { ExampleHeader } from '../../examples/ExampleHeader';
import { GridView } from './GridView';

/** Any registered grid on a plain page: the columns, filters, sorting, grouping and search its definition allows. */
export default async function GridPage({ params }: { params: Promise<{ id: string }> }) {
  const { id } = await params;
  const path = `/grids/${encodeURIComponent(id)}`;
  const schema = await getSchema(id);

  return (
    <div className="grid-page">
      {exampleAt(path) ? (
        <ExampleHeader path={path} />
      ) : (
        <p className="example-crumbs">
          <Link href="/">Examples</Link> / <code>{id}</code>
        </p>
      )}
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
