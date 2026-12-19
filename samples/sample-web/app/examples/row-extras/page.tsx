import { getSchema } from '@/lib/api';
import { ExampleHeader } from '../ExampleHeader';
import { RowExtrasExample } from './RowExtrasExample';

/** Example: row extras (Enrich), rendered as action buttons. */
export default async function RowExtrasPage() {
  const schema = await getSchema('trade-queue');
  return (
    <div className="grid-page">
      <ExampleHeader path="/examples/row-extras" />
      {!schema.ok ? (
        <div className="error-box" role="alert">
          <strong>Could not load the trade-queue grid.</strong>
          <p>{schema.message}</p>
        </div>
      ) : (
        <RowExtrasExample initialSchema={schema.data} />
      )}
    </div>
  );
}
