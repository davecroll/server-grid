import { getSchema } from '@/lib/api';
import { Queue } from './Queue';

/** A work queue: database rows, with actions from a workflow service (the grid's "workflow" extra). */
export default async function QueuePage() {
  const schema = await getSchema('trade-queue');
  if (!schema.ok) {
    return (
      <div className="page">
        <div className="error-box" role="alert">
          <strong>Could not load the trade queue.</strong>
          <p>{schema.message}</p>
        </div>
      </div>
    );
  }
  return <Queue initialSchema={schema.data} />;
}
