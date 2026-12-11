import { useEffect } from 'react';
import { isOver, type Call, type Client } from '../app';
import { againText, stateText, typeText } from './texts';
import { useAction } from './useAction';

const actions = { accept: 'Accept', decline: 'Decline', cancel: 'Cancel', 'hang-up': 'Hang up' };

function actionsFor(call: Call): (keyof typeof actions)[] {
  switch (call.state) {
    case 'connecting':
    case 'ringing':
      return call.role === 'caller' ? ['cancel'] : ['accept', 'decline'];
    case 'provisioning':
      return [call.role === 'caller' ? 'cancel' : 'hang-up'];
    case 'ready':
      return ['hang-up'];
    default:
      return [];
  }
}

export function CallCard({
  client,
  call,
  doubtful,
  link,
  connected,
  rings,
}: {
  client: Client;
  call: Call;
  /** Nobody knows whether it goes on. */
  doubtful: boolean;
  link: string | null;
  connected: boolean;
  /** It can be heard in this browser. */
  rings: boolean;
}) {
  const { busy, problem, run } = useAction();
  const { id, state, role, type, otherUser } = call;

  // The card is on the page now; that is what the report says.
  const incoming = role === 'recipient' && state === 'connecting' && !doubtful;
  useEffect(() => (incoming ? client.present(id) : undefined), [client, id, incoming]);

  return (
    <section className="card call" aria-label={typeText(call)}>
      <p>{typeText(call)}</p>
      <h2>{otherUser.displayName}</h2>
      <p role="status">{doubtful && !connected ? 'No connection' : stateText(call)}</p>
      {state === 'ready' && call.onThisDevice && (
        <>
          {link ? (
            <a className="main" href={link} target="_blank" rel="noopener noreferrer">
              Open meeting
            </a>
          ) : (
            <p>Getting the link…</p>
          )}
          <p>
            <small>The meeting stays open when you hang up here.</small>
          </p>
        </>
      )}
      <p className="problem" role="alert">
        {problem}
      </p>
      <div className="actions">
        {(doubtful ? [] : actionsFor(call)).map((action) => (
          <button
            key={action}
            className={action}
            disabled={busy}
            onClick={() => void run(() => client.act(id, action))}
          >
            {actions[action]}
          </button>
        ))}
        {rings && <button onClick={() => client.silence(id)}>Mute</button>}
        {isOver(call) && (
          <>
            <button
              className="accept"
              disabled={busy || !connected}
              onClick={() => void run(() => client.call(otherUser.id, type))}
            >
              {againText(call)}
            </button>
            <button onClick={() => client.close(id)}>Close</button>
          </>
        )}
      </div>
    </section>
  );
}
