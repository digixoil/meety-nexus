import { useEffect, useSyncExternalStore } from 'react';
import { isOver, type Client } from '../app';
import { CallCard } from './CallCard';
import { Devices } from './Devices';
import { History } from './History';
import { People } from './People';
import { RingingSettings } from './RingingSettings';
import { SignIn } from './SignIn';

export function App({ client }: { client: Client }) {
  const {
    account,
    offeredCode,
    user,
    connected,
    call,
    doubtful,
    link,
    history,
    contacts,
    devices,
    ringing,
    silenced,
    soundBlocked,
    notifications,
  } = useSyncExternalStore(client.subscribe, client.getState);
  useEffect(() => client.start(), [client]);

  const unanswered = call?.role === 'recipient' && ['connecting', 'ringing'].includes(call.state);
  const { becomesMeeting } = client;
  const calling = unanswered && !doubtful && !becomesMeeting;
  const missed = history.unseen > 0 ? `(${history.unseen}) ` : '';
  return (
    <main>
      <title>{calling ? `${call.otherUser.displayName} is calling` : `${missed}Meety Nexus`}</title>
      <header>
        <h1>
          <picture>
            <source
              srcSet="/branding/meety-nexus-logo-dark.svg"
              media="(prefers-color-scheme: dark)"
            />
            <img
              className="logo"
              src="/branding/meety-nexus-logo-light.svg"
              alt="Meety Nexus"
              width="745"
              height="145"
            />
          </picture>
        </h1>
        {user && <span>{user.displayName}</span>}
      </header>
      {account === 'checking' && <p role="status">Connecting…</p>}
      {account === 'signedOut' && (
        <SignIn key={offeredCode} client={client} offeredCode={offeredCode} />
      )}
      {account === 'signedIn' && (
        <>
          <p role="status" className={connected ? 'connection' : 'connection lost'}>
            {connected ? 'Connected' : 'Not connected. You cannot be called.'}
          </p>
          {soundBlocked && ringing?.sound && !becomesMeeting && (
            <p>
              <button onClick={() => void client.allowSound()}>Turn on sound</button>{' '}
              <small>Otherwise calls do not ring here.</small>
            </p>
          )}
          {offeredCode && (
            <div className="card" role="group" aria-label="Code">
              <p>
                This browser is signed in already. To use the code from the link, sign out under “My
                devices”.
              </p>
              <div className="actions">
                <button onClick={client.dropCode}>Close</button>
              </div>
            </div>
          )}
          {becomesMeeting && (!call || unanswered) && <p>Starting the call…</p>}
          {call && !(becomesMeeting && unanswered) && (
            <CallCard
              key={call.id}
              client={client}
              call={call}
              doubtful={doubtful}
              link={link}
              connected={connected}
              rings={calling && !!ringing?.sound && !soundBlocked && silenced !== call.id}
            />
          )}
          {!becomesMeeting && (!call || isOver(call)) && (
            <>
              <People client={client} contacts={contacts} connected={connected} />
              <History client={client} history={history} connected={connected} />
              {ringing && (
                <RingingSettings
                  client={client}
                  ringing={ringing}
                  notifications={notifications}
                  connected={connected}
                />
              )}
              <Devices client={client} devices={devices} connected={connected} />
            </>
          )}
        </>
      )}
    </main>
  );
}
