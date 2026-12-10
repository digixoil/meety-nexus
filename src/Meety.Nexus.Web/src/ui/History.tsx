import { useState } from 'react';
import type { Client, HistoryState, PastCall } from '../app';
import { againText, outcomeText, timeText } from './texts';
import { useAction } from './useAction';

export function History({
  client,
  history: { missedOnly, calls, more, fresh },
  connected,
}: {
  client: Client;
  history: HistoryState;
  connected: boolean;
}) {
  const { busy, problem, run } = useAction();
  // The question is about the calls that were on the screen then. If others appear, it goes away.
  const [asked, setAsked] = useState<readonly PastCall[] | null>(null);
  const asking = calls !== null && asked === calls;

  return (
    <section className="card" aria-labelledby="history">
      <div className="bar">
        <h2 id="history">Calls</h2>
        {[false, true].map((missed) => (
          <button
            key={String(missed)}
            aria-pressed={missed === missedOnly}
            onClick={() => client.filterHistory(missed)}
          >
            {missed ? 'Missed' : 'All'}
          </button>
        ))}
      </div>
      <p className="problem" role="alert">
        {problem}
      </p>
      {!calls && <p>Loading…</p>}
      {calls?.length === 0 && <p>{missedOnly ? 'No missed calls' : 'No calls yet'}</p>}
      <ul className="people">
        {calls?.map((call) => {
          const { id, type, otherUser, startedAt } = call;
          const name = otherUser?.displayName ?? 'Removed user';
          return (
            <li key={id}>
              <span>
                {name} {fresh.has(id) && <strong className="new">New</strong>}
                <br />
                <small>
                  <span className={call.missed ? 'missed' : undefined}>{outcomeText(call)}</span>
                  {` · ${type === 'video' ? 'Video' : 'Audio'} · `}
                  <time dateTime={startedAt}>{timeText(startedAt)}</time>
                </small>
              </span>
              {otherUser && call.canCall && (
                <button
                  disabled={busy || !connected}
                  aria-label={`${againText(call)}: ${name}, ${type}`}
                  onClick={() => void run(() => client.call(otherUser.id, type))}
                >
                  {againText(call)}
                </button>
              )}
            </li>
          );
        })}
      </ul>
      <div className="actions">
        {more && (
          <button disabled={busy || !connected} onClick={() => void run(client.olderCalls)}>
            Show older
          </button>
        )}
        {calls && calls.length > 0 && !asking && (
          <button disabled={busy || !connected} onClick={() => setAsked(calls)}>
            Clear history
          </button>
        )}
      </div>
      {calls && calls.length > 0 && asking && (
        <div role="group" aria-label="Clear history">
          <p>Clear all your calls, on all your devices?</p>
          <div className="actions">
            <button
              className="decline"
              disabled={busy || !connected}
              onClick={() => {
                setAsked(null);
                void run(client.clearHistory);
              }}
            >
              Clear
            </button>
            <button onClick={() => setAsked(null)}>Keep</button>
          </div>
        </div>
      )}
    </section>
  );
}
