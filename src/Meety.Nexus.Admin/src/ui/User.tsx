import { useCallback, useState } from 'react';
import type { CodeAnswer, DeviceInfo, Session, UserInfo } from '../api';
import { useAction, useLoaded } from './hooks';
import { Careful, Field, PageTitle, ProblemLine } from './parts';
import { timeText } from './texts';

const every = 10_000;

export function User({ session, id }: { session: Session; id: string }) {
  const load = useCallback(
    async (signal: AbortSignal) => {
      const [user, { devices }] = await Promise.all([
        session.requests.user(id, signal),
        session.requests.devices(id, signal),
      ]);
      return { user, devices };
    },
    [session, id],
  );
  const { value, problem, reload } = useLoaded(session, load, every);
  return (
    <main>
      <p>
        <a href="#/users">All users</a>
      </p>
      <ProblemLine text={problem} />
      {value && (
        <>
          <PageTitle>{value.user.loginName}</PageTitle>
          <Names
            key={`${value.user.loginName}/${value.user.displayName}`}
            session={session}
            user={value.user}
            changed={reload}
          />
          <Email key={value.user.email} session={session} user={value.user} changed={reload} />
          {value.user.picture && <Picture session={session} user={value.user} changed={reload} />}
          {!value.user.disabled && <Code session={session} user={value.user} changed={reload} />}
          <Devices session={session} id={id} devices={value.devices} changed={reload} />
          <Account session={session} user={value.user} changed={reload} />
        </>
      )}
      {!value && !problem && <p>Loading…</p>}
    </main>
  );
}

interface Part {
  session: Session;
  user: UserInfo;
  changed: () => void;
}

function Names({ session, user, changed }: Part) {
  const [login, setLogin] = useState(user.loginName);
  const [name, setName] = useState(user.displayName);
  const { busy, problem, run } = useAction(session);
  return (
    <form
      className="card"
      aria-label="Names"
      onSubmit={(event) => {
        event.preventDefault();
        void run(async () => {
          await session.requests.changeUser(user.id, { loginName: login, displayName: name });
          changed();
        });
      }}
    >
      <div className="line">
        <Field
          label="Login name"
          value={login}
          onChange={(event) => setLogin(event.target.value)}
          autoComplete="off"
          maxLength={64}
          required
        />
        <Field
          label="Display name"
          value={name}
          onChange={(event) => setName(event.target.value)}
          autoComplete="off"
          maxLength={64}
          required
        />
        <button disabled={busy || (login === user.loginName && name === user.displayName)}>
          Save
        </button>
      </div>
      <ProblemLine text={problem} />
      <small>
        Created {timeText(user.createdAt)}. <a href={`#/audit?user=${user.id}`}>Audit records</a>
      </small>
    </form>
  );
}

/** What an administrator enters counts as confirmed. */
function Email({ session, user, changed }: Part) {
  const [email, setEmail] = useState(user.email ?? '');
  const { busy, problem, run } = useAction(session);
  return (
    <form
      className="card"
      aria-label="E-mail address"
      onSubmit={(event) => {
        event.preventDefault();
        void run(async () => {
          await session.requests.changeUser(user.id, { email: email.trim() });
          changed();
        });
      }}
    >
      <div className="line">
        <Field
          label="E-mail"
          type="email"
          value={email}
          onChange={(event) => setEmail(event.target.value)}
          autoComplete="off"
        />
        <button disabled={busy || email.trim() === (user.email ?? '')}>Save</button>
      </div>
      <small>With sign-in by e-mail, whoever reads this mailbox can sign in as this user.</small>
      <ProblemLine text={problem} />
    </form>
  );
}

function Picture({ session, user, changed }: Part) {
  return (
    <section className="card" aria-labelledby="picture">
      <h2 id="picture">Picture</h2>
      <img
        className="picture"
        src={`/admin/v1/users/${user.id}/picture/${user.picture}`}
        alt={`Picture of ${user.displayName}`}
        width="96"
        height="96"
      />
      <Careful
        label="Remove"
        effect="Everybody sees the initials again. The user can choose another picture."
        session={session}
        work={() => session.requests.removePicture(user.id).then(changed)}
      />
    </section>
  );
}

/** The code is only in this part of the page. It is gone as soon as somebody leaves it. */
function Code({ session, user, changed }: Part) {
  const [code, setCode] = useState<CodeAnswer>();
  const { busy, problem, run } = useAction(session);
  const shown = code && user.codeExpiresAt ? code : undefined;
  return (
    <section className="card" aria-labelledby="code">
      <h2 id="code">One-time code</h2>
      {shown ? (
        <>
          <p>
            <code className="code">{shown.code}</code>
          </p>
          <p>
            Or this link: <code>{shown.url}</code>
          </p>
          <p>Shown only now. Valid until {timeText(shown.expiresAt)}.</p>
        </>
      ) : (
        <p>
          {user.codeExpiresAt
            ? `There is an unused code, valid until ${timeText(user.codeExpiresAt)}.`
            : 'With a code the user signs in on one more device.'}
        </p>
      )}
      <div className="actions">
        <button
          disabled={busy}
          onClick={() =>
            void run(async () => {
              const created = await session.requests.createCode(user.id);
              setCode(created);
              changed();
            })
          }
        >
          {user.codeExpiresAt ? 'Replace code' : 'Create code'}
        </button>
        {user.codeExpiresAt && (
          <button
            disabled={busy}
            onClick={() =>
              void run(async () => {
                await session.requests.withdrawCode(user.id);
                setCode(undefined);
                changed();
              })
            }
          >
            Withdraw code
          </button>
        )}
      </div>
      <ProblemLine text={problem} />
    </section>
  );
}

function Devices({
  session,
  id,
  devices,
  changed,
}: {
  session: Session;
  id: string;
  devices: DeviceInfo[];
  changed: () => void;
}) {
  return (
    <section className="card" aria-labelledby="devices">
      <h2 id="devices">Devices</h2>
      {devices.length === 0 ? (
        <p>No device is signed in.</p>
      ) : (
        <>
          <table>
            <thead>
              <tr>
                <th>Name</th>
                <th>Since</th>
                <th>Last contact</th>
                <th>
                  <span className="hidden">Sign out</span>
                </th>
              </tr>
            </thead>
            <tbody>
              {devices.map((device) => (
                <tr key={device.id}>
                  <td>{device.name}</td>
                  <td>{timeText(device.enrolledAt)}</td>
                  <td>{device.connected ? 'Connected' : timeText(device.lastContactAt)}</td>
                  <td>
                    <Careful
                      label="Sign out"
                      effect={`${device.name} is signed out and needs a new code.`}
                      session={session}
                      work={() => session.requests.removeDevice(id, device.id).then(changed)}
                    />
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
          <Careful
            label="Sign out all devices"
            effect="All devices of this user need a new code. An unused code stops working."
            session={session}
            work={() => session.requests.removeAllDevices(id).then(changed)}
          />
        </>
      )}
    </section>
  );
}

function Account({ session, user, changed }: Part) {
  const { busy, problem, run } = useAction(session);
  return (
    <section className="card" aria-labelledby="account">
      <h2 id="account">Account{user.disabled && ': disabled'}</h2>
      {user.disabled ? (
        <div className="actions">
          <button
            disabled={busy}
            onClick={() =>
              void run(() =>
                session.requests.changeUser(user.id, { disabled: false }).then(changed),
              )
            }
          >
            Enable
          </button>
        </div>
      ) : (
        <Careful
          label="Disable"
          effect="The user is signed out everywhere and cannot sign in. A present call ends. You can enable the user again."
          session={session}
          work={() => session.requests.changeUser(user.id, { disabled: true }).then(changed)}
        />
      )}
      <Careful
        label="Delete"
        effect={`${user.loginName} is deleted with devices, directory and settings. This cannot be undone.`}
        session={session}
        work={async () => {
          await session.requests.deleteUser(user.id);
          location.hash = '#/users';
        }}
      />
      <ProblemLine text={problem} />
    </section>
  );
}
