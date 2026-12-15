import { getDesks, getSchema } from '@/lib/api';
import { Blotter } from './Blotter';

/** Page filters and a page-only column over the trades grid. */
export default async function BlotterPage() {
  const [schema, desks] = await Promise.all([getSchema('trades'), getDesks()]);
  if (!schema.ok || !desks.ok) {
    return (
      <div className="page">
        <div className="error-box" role="alert">
          <strong>Could not load the trades grid.</strong>
          <p>{!schema.ok ? schema.message : !desks.ok ? desks.message : ''}</p>
        </div>
      </div>
    );
  }
  return <Blotter initialSchema={schema.data} desks={desks.data} />;
}
