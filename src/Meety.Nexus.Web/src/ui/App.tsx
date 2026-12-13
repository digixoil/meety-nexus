import { useEffect, useState, useSyncExternalStore, type ReactNode } from 'react';
import { AppShell, Avatar, IconButton, NavItem, NavRail, TopBar } from '@meety-labs/ui';
import { isOver, type Client, type ClientState } from '../app';
import { CallCard } from './CallCard';
import type { Shown } from './Contacts';
import { ContactsPage } from './ContactsPage';
import { Devices } from './Devices';
import { History } from './History';
import { Icon, type IconName } from './icons';
import { Settings } from './Settings';
import { SignIn } from './SignIn';
import { useTheme, type Theme } from './theme';

const pages = ['contacts', 'history', 'devices', 'settings'] as const;
type Page = (typeof pages)[number];
const pageNames: Record<Page, string> = {
  contacts: 'Contacts',
  history: 'History',
  devices: 'Devices',
  settings: 'Settings',
};
const pageIcons: Record<Page, IconName> = {
  contacts: 'users',
  history: 'history',
  devices: 'devices',
  settings: 'settings',
};

export function App({ client }: { client: Client }) {
  const state = useSyncExternalStore(client.subscribe, client.getState);
  const { account, offeredCode, user, connected, call, doubtful, link, history } = state;
  const { theme, shown, choose } = useTheme();
  useEffect(() => client.start(), [client]);

  const unanswered = call?.role === 'recipient' && ['connecting', 'ringing'].includes(call.state);
  const { becomesMeeting } = client;
  const calling = unanswered && !doubtful && !becomesMeeting;
  const missed = history.unseen > 0 ? `(${history.unseen}) ` : '';
  const title = calling ? `${call.otherUser.displayName} is calling` : `${missed}Meety Nexus`;

  const topBar = (
    <TopBar
      brand={
        <h1 className="brand">
          <img
            className="logo"
            src={`/branding/meety-nexus-logo-${shown}.svg`}
            alt="Meety Nexus"
            width="745"
            height="145"
          />
        </h1>
      }
    >
      {account === 'signedIn' && !becomesMeeting && (
        <p role="status" className="status">
          <i className={connected ? 'dot' : 'dot off'} />
          {connected ? 'Connected' : 'Not connected'}
        </p>
      )}
      {!becomesMeeting && (
        <IconButton
          label={shown === 'dark' ? 'Light theme' : 'Dark theme'}
          icon={<Icon name={shown === 'dark' ? 'sun' : 'moon'} />}
          onClick={() => choose(shown === 'dark' ? 'light' : 'dark')}
        />
      )}
    </TopBar>
  );

  if (account !== 'signedIn' || becomesMeeting) {
    return (
      <AppShell header={topBar}>
        <title>{title}</title>
        <div className="center">
          {account === 'checking' && <p role="status">Connecting…</p>}
          {account === 'signedOut' && (
            <SignIn key={offeredCode} client={client} offeredCode={offeredCode} />
          )}
          {account === 'signedIn' && (!call || unanswered) && <p>Starting the call…</p>}
          {account === 'signedIn' && call && !unanswered && (
            <CallCard
              key={call.id}
              client={client}
              call={call}
              doubtful={doubtful}
              link={link}
              connected={connected}
              rings={false}
            />
          )}
        </div>
      </AppShell>
    );
  }

  // Everything the user chose here belongs to this account: a new account starts afresh.
  return (
    <Workspace
      key={user?.id ?? ''}
      client={client}
      state={state}
      topBar={topBar}
      title={title}
      calling={calling}
      theme={theme}
      chooseTheme={choose}
    />
  );
}

/** The pages of a signed-in user. Their state lives as long as the account is signed in here. */
function Workspace({
  client,
  state,
  topBar,
  title,
  calling,
  theme,
  chooseTheme,
}: {
  client: Client;
  state: ClientState;
  topBar: ReactNode;
  title: string;
  calling: boolean;
  theme: Theme;
  chooseTheme: (theme: Theme) => void;
}) {
  const { offeredCode, user, connected, call, doubtful, link, history } = state;
  const { ringing, silenced, soundBlocked } = state;
  const [page, setPage] = useState<Page>('contacts');
  /** Whom the user has chosen, and during which call: a new call takes the details. */
  const [chosen, setChosen] = useState<{ person: Shown | null; during: string | null }>({
    person: null,
    during: null,
  });
  /** Where list and details do not fit beside each other: the details are shown. */
  const [details, setDetails] = useState(false);
  const free = connected && (!call || isOver(call));

  // The present call is shown once: in the details of its person, or above everything else.
  const onContacts = page === 'contacts';
  const callInDetails =
    onContacts && !!call && (chosen.during !== call.id || chosen.person?.id === call.otherUser.id);
  const callCard = (floating: boolean): ReactNode =>
    call && (
      <CallCard
        key={call.id}
        client={client}
        call={call}
        doubtful={doubtful}
        link={link}
        connected={connected}
        rings={calling && !!ringing?.sound && !soundBlocked && silenced !== call.id}
        floating={floating}
      />
    );
  const detailPerson: Shown | null = callInDetails ? call.otherUser : chosen.person;
  const go = (next: Page) => {
    setPage(next);
    setDetails(false);
  };

  const notices = (
    <div className="notices">
      {!connected && <p className="banner">Not connected. You cannot be called.</p>}
      {soundBlocked && ringing?.sound && (
        <p className="banner info">
          <button className="secondary" onClick={() => void client.allowSound()}>
            Turn on sound
          </button>
          Otherwise calls do not ring here.
        </p>
      )}
      {offeredCode && (
        <div className="banner info" role="group" aria-label="Code">
          <p>
            This browser is signed in already. To use the code from the link, sign out under
            “Devices”.
          </p>
          <button className="secondary" onClick={client.dropCode}>
            Close
          </button>
        </div>
      )}
    </div>
  );

  return (
    <AppShell
      header={topBar}
      navigation={
        <NavRail
          label="Pages"
          footer={
            user && (
              <Avatar
                name={user.displayName}
                toneKey="accent"
                shape="round"
                size="small"
                title={user.displayName}
              />
            )
          }
        >
          {pages.map((name) => (
            <NavItem
              key={name}
              icon={<Icon name={pageIcons[name]} />}
              label={pageNames[name]}
              current={name === page}
              end={name === 'settings'}
              badge={name === 'history' && history.unseen > 0 ? history.unseen : undefined}
              aria-label={
                name === 'history' && history.unseen > 0
                  ? `History, ${history.unseen} missed`
                  : undefined
              }
              onClick={() => go(name)}
            />
          ))}
        </NavRail>
      }
    >
      <title>{title}</title>
      {onContacts ? (
        <ContactsPage
          client={client}
          contacts={state.contacts}
          history={history}
          connected={connected}
          free={free}
          person={detailPerson}
          showDetail={details || callInDetails}
          onSelect={(person) => {
            setChosen({ person, during: call?.id ?? null });
            setDetails(true);
          }}
          onBack={() => {
            setDetails(false);
            setChosen({ person: null, during: call?.id ?? null });
          }}
          call={callInDetails ? callCard(false) : null}
          notices={notices}
        />
      ) : (
        <div className="stage">
          {notices}
          {page === 'history' && (
            <History client={client} history={history} free={free} connected={connected} />
          )}
          {page === 'devices' && (
            <Devices client={client} devices={state.devices} connected={connected} />
          )}
          {page === 'settings' && (
            <Settings
              client={client}
              user={user}
              ringing={ringing}
              notifications={state.notifications}
              connected={connected}
              theme={theme}
              chooseTheme={chooseTheme}
            />
          )}
        </div>
      )}
      {!callInDetails && callCard(true)}
    </AppShell>
  );
}
