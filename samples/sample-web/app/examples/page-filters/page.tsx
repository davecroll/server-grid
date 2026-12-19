import { getDesks, getSchema } from '@/lib/api';
import { ExampleHeader } from '../ExampleHeader';
import { PageFiltersExample } from './PageFiltersExample';

/** Example: page filters, and the grid's search box placed among them. */
export default async function PageFiltersPage() {
  const [schema, desks] = await Promise.all([getSchema('trades'), getDesks()]);
  return (
    <div className="grid-page">
      <ExampleHeader path="/examples/page-filters" />
      {!schema.ok || !desks.ok ? (
        <div className="error-box" role="alert">
          <strong>Could not load the trades grid.</strong>
          <p>{!schema.ok ? schema.message : !desks.ok ? desks.message : ''}</p>
        </div>
      ) : (
        <PageFiltersExample initialSchema={schema.data} desks={desks.data} />
      )}
    </div>
  );
}
