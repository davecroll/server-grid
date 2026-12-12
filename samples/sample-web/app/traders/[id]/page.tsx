import Link from 'next/link';
import { getTrader } from '@/lib/api';

const number = new Intl.NumberFormat('en-US', { maximumFractionDigits: 2, minimumFractionDigits: 0 });

/** Stub page for the trader links in the trade grids. Data comes from the API's /api/traders/{id}. */
export default async function TraderPage({ params }: { params: Promise<{ id: string }> }) {
  const { id } = await params;
  const traderId = Number(id);
  const trader = Number.isInteger(traderId) ? await getTrader(traderId) : undefined;

  return (
    <div className="page trader">
      <Link href="/grids/trades">← Trades</Link>
      {!trader ? (
        <p className="muted">Invalid trader id.</p>
      ) : !trader.ok ? (
        <div className="error-box" role="alert">
          <strong>Could not load trader #{id}.</strong>
          <p>{trader.message}</p>
        </div>
      ) : !trader.data ? (
        <p className="muted">There is no trader #{id}.</p>
      ) : (
        <>
          <h1>
            {trader.data.name} <small>#{trader.data.id}</small>
          </h1>
          <dl>
            <dt>Trades</dt>
            <dd>{number.format(trader.data.trades)}</dd>
            <dt>Counterparties</dt>
            <dd>{number.format(trader.data.counterparties)}</dd>
            <dt>Notional (all currencies)</dt>
            <dd>{number.format(trader.data.notional)}</dd>
            <dt>First trade</dt>
            <dd>{trader.data.firstTrade ?? '—'}</dd>
            <dt>Last trade</dt>
            <dd>{trader.data.lastTrade ?? '—'}</dd>
          </dl>
          <p className="muted">
            A stub page for the trader links in the trade grids. Its data comes from <code>/api/traders/{id}</code>,
            one SQL query in the sample API.
          </p>
        </>
      )}
    </div>
  );
}
