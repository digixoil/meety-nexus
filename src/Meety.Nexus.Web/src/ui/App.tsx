import { useEffect, useSyncExternalStore } from 'react';
import { isOver, type Client } from '../app';
import { CallCard } from './CallCard';
import { History } from './History';
import { People } from './People';
import { SignIn } from './SignIn';

export function App({ client }: { client: Client }) {
  const { account, user, connected, call, link, history } = useSyncExternalStore(
    client.subscribe,
    client.getState,
  );
  useEffect(() => client.start(), [client]);

  const unanswered = call?.role === 'recipient' && ['connecting', 'ringing'].includes(call.state);
  const { becomesMeeting } = client;
  const calling = unanswered && !becomesMeeting;
  const missed = history.unseen > 0 ? `(${history.unseen}) ` : '';
  return (
    <main>
      <title>{calling ? `${call.otherUser.displayName} is calling` : `${missed}Meety Nexus`}</title>
      <header>
        <h1>Meety Nexus</h1>
        {user && <span>{user.displayName}</span>}
      </header>
      {account === 'checking' && <p role="status">Connecting…</p>}
      {account === 'signedOut' && <SignIn client={client} />}
      {account === 'signedIn' && (
        <>
          <p role="status" className={connected ? 'connection' : 'connection lost'}>
            {connected ? 'Connected' : 'Not connected. You cannot be called.'}
          </p>
          {becomesMeeting && (!call || unanswered) && <p>Starting the call…</p>}
          {call && !(becomesMeeting && unanswered) && (
            <CallCard key={call.id} client={client} call={call} link={link} connected={connected} />
          )}
          {!becomesMeeting && (!call || isOver(call)) && (
            <>
              <People client={client} connected={connected} />
              <History client={client} history={history} connected={connected} />
            </>
          )}
        </>
      )}
    </main>
  );
}
