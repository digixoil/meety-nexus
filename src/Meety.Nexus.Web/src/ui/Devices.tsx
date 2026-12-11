import { useEffect, useState } from 'react';
import type { Client, NewCode, OwnDevice } from '../app';
import { QrCode } from './QrCode';
import { timeText } from './texts';
import { useAction } from './useAction';

/** The devices in which the user is signed in. They are fetched only while somebody looks at them. */
export function Devices({
  client,
  devices,
  connected,
}: {
  client: Client;
  devices: readonly OwnDevice[] | null;
  connected: boolean;
}) {
  const [open, setOpen] = useState(false);
  useEffect(() => (open ? client.watchDevices() : undefined), [client, open]);

  return (
    <section className="card" aria-labelledby="devices">
      <div className="bar">
        <h2 id="devices">My devices</h2>
        <button aria-expanded={open} onClick={() => setOpen(!open)}>
          {open ? 'Hide' : 'Show'}
        </button>
      </div>
      {open && !devices && <p>Loading…</p>}
      {open && devices && (
        <>
          <ul className="people">
            {devices.map((device) => (
              <Device
                key={device.id}
                client={client}
                device={device}
                only={devices.length === 1}
                connected={connected}
              />
            ))}
          </ul>
          <AddDevice client={client} devices={devices} connected={connected} />
        </>
      )}
    </section>
  );
}

function Device({
  client,
  device: { id, name, current, connected: online, enrolledAt, lastContactAt },
  only,
  connected,
}: {
  client: Client;
  device: OwnDevice;
  only: boolean;
  connected: boolean;
}) {
  const { busy, problem, run } = useAction();
  const [open, setOpen] = useState<'rename' | 'remove' | null>(null);
  const [newName, setNewName] = useState(name);
  const contact = online ? 'Connected' : `Last contact ${timeText(lastContactAt)}`;
  const disabled = busy || !connected;

  return (
    <li className="device">
      <span>
        {name} {current && <strong>This device</strong>}
        <br />
        <small>{`${contact} · Signed in ${timeText(enrolledAt)}`}</small>
      </span>
      {!open && (
        <>
          <button
            disabled={disabled}
            aria-label={`Rename ${name}`}
            onClick={() => {
              setNewName(name);
              setOpen('rename');
            }}
          >
            Rename
          </button>
          <button
            className="decline"
            disabled={disabled}
            aria-label={current ? undefined : `Remove ${name}`}
            onClick={() => setOpen('remove')}
          >
            {current ? 'Sign out' : 'Remove'}
          </button>
        </>
      )}
      {open === 'rename' && (
        <form
          className="line"
          onSubmit={(event) => {
            event.preventDefault();
            void run(() => client.renameDevice(id, newName).then(() => setOpen(null)));
          }}
        >
          <label>
            New name
            <input
              value={newName}
              onChange={({ target }) => setNewName(target.value)}
              maxLength={64}
              autoFocus
              required
            />
          </label>
          <button disabled={disabled}>Save</button>
          <button type="button" onClick={() => setOpen(null)}>
            Cancel
          </button>
        </form>
      )}
      {open === 'remove' && (
        <div role="group" aria-label={current ? 'Sign out' : 'Remove'}>
          <p>{removalText(name, current, only)}</p>
          <div className="actions">
            <button
              className="decline"
              disabled={disabled}
              onClick={() =>
                void run(() =>
                  current ? client.signOut() : client.removeDevice(id).then(() => setOpen(null)),
                )
              }
            >
              {current ? 'Sign out' : 'Remove'}
            </button>
            <button onClick={() => setOpen(null)}>Cancel</button>
          </div>
        </div>
      )}
      <p className="problem" role="alert">
        {problem}
      </p>
    </li>
  );
}

const removalText = (name: string, current: boolean, only: boolean) => {
  if (!current) {
    return `Remove ${name}? It is signed out at once.`;
  }
  return only
    ? 'This is your only device. To come back you need a code from the operator.'
    : 'Sign out this browser? You can let it in again from another device.';
};

function AddDevice({
  client,
  devices,
  connected,
}: {
  client: Client;
  devices: readonly OwnDevice[];
  connected: boolean;
}) {
  const { busy, problem, run } = useAction();
  const [offer, setOffer] = useState<{ code: NewCode; known: ReadonlySet<string> } | null>(null);
  const [copied, setCopied] = useState(false);
  const added = offer && devices.find(({ id }) => !offer.known.has(id));

  useEffect(() => {
    if (!offer) {
      return;
    }
    const timer = setTimeout(() => setOffer(null), offer.code.secondsLeft * 1000);
    return () => clearTimeout(timer);
  }, [offer]);

  return (
    <>
      <p role="status">{added && `${added.name} is signed in.`}</p>
      {offer && !added && (
        <div className="offer" role="group" aria-label="New device">
          <p>Scan this, open the link, or type the code on the other device.</p>
          <QrCode text={offer.code.url} label="QR code of the link" />
          <strong className="code">{offer.code.code}</strong>
          <p>
            <small>{`Works once, for ${Math.round(offer.code.secondsLeft / 60)} minutes.`}</small>
          </p>
        </div>
      )}
      <p className="problem" role="alert">
        {problem}
      </p>
      <div className="actions">
        {offer && !added ? (
          <>
            <button
              onClick={() =>
                void client.copy(offer.code.url).then(
                  () => setCopied(true),
                  () => setCopied(false),
                )
              }
            >
              {copied ? 'Copied' : 'Copy link'}
            </button>
            <button onClick={() => setOffer(null)}>Close</button>
          </>
        ) : (
          <button
            disabled={busy || !connected}
            onClick={() =>
              void run(async () => {
                const known = new Set(devices.map(({ id }) => id));
                setCopied(false);
                setOffer({ code: await client.createCode(), known });
              })
            }
          >
            Add a device
          </button>
        )}
      </div>
    </>
  );
}
