import { useEffect, useState } from 'react';
import {
  Button,
  EmptyState,
  ErrorMessage,
  InlineConfirm,
  ItemRow,
  Page,
  Tag,
  TextField,
} from '@meety-labs/ui';
import type { Client, NewCode, OwnDevice } from '../app';
import { Icon } from './icons';
import { QrCode } from './QrCode';
import { timeText } from './texts';
import { useAction } from './useAction';

/** What is open at a device: its new name, or the question before it goes. */
export type Editing = { id: string; mode: 'rename' | 'remove' } | null;

/** A code for a new device, and the devices there were when it was made. */
export interface Offer {
  code: NewCode;
  known: ReadonlySet<string>;
}

/** The devices in which the user is signed in. Shows only what it is given. */
export function DevicesView({
  devices,
  editing,
  onEdit,
  onRename,
  onRemove,
  canChange,
  problemAt,
  problem,
  offer,
  copied,
  onAdd,
  onCopy,
  onCloseOffer,
}: {
  devices: readonly OwnDevice[] | null;
  editing: Editing;
  onEdit: (editing: Editing) => void;
  onRename: (id: string, name: string) => void;
  /** Removes another device, or signs out this one. */
  onRemove: (device: OwnDevice) => void;
  /** Connected, and no other change runs. */
  canChange: boolean;
  /** Where the problem belongs: the id of a device, or `add`. */
  problemAt: string | null;
  problem: string;
  offer: Offer | null;
  /** Whether the link was copied, while the code is shown. */
  copied: boolean | null;
  onAdd: () => void;
  onCopy: () => void;
  onCloseOffer: () => void;
}) {
  const added = offer && devices?.find(({ id }) => !offer.known.has(id));
  const shownOffer = offer && !added ? offer.code : null;

  return (
    <Page title="My devices">
      {!devices && <EmptyState>Loading…</EmptyState>}
      {devices && (
        <>
          <ul className="devices">
            {devices.map((device) => (
              <DeviceRow
                key={device.id}
                device={device}
                only={devices.length === 1}
                open={editing?.id === device.id ? editing.mode : null}
                onEdit={(mode) => onEdit(mode ? { id: device.id, mode } : null)}
                onRename={(name) => onRename(device.id, name)}
                onRemove={() => onRemove(device)}
                canChange={canChange}
                problem={problemAt === device.id ? problem : ''}
              />
            ))}
          </ul>
          <p role="status">{added && `${added.name} is signed in.`}</p>
          {shownOffer && (
            <div className="offer" role="group" aria-label="New device">
              <p>Scan this, open the link, or type the code on the other device.</p>
              <QrCode text={shownOffer.url} label="QR code of the link" />
              <strong className="code">{shownOffer.code}</strong>
              <p>
                <small>{`Works once, for ${Math.round(shownOffer.secondsLeft / 60)} minutes.`}</small>
              </p>
            </div>
          )}
          <ErrorMessage>
            {(problemAt === 'add' && problem) ||
              (shownOffer && copied === false ? 'The link could not be copied.' : '')}
          </ErrorMessage>
          <div className="actions start">
            {shownOffer ? (
              <>
                <Button onClick={onCopy}>{copied ? 'Copied' : 'Copy link'}</Button>
                <Button onClick={onCloseOffer}>Close</Button>
              </>
            ) : (
              <Button variant="primary" disabled={!canChange} onClick={onAdd}>
                Add a device
              </Button>
            )}
          </div>
        </>
      )}
    </Page>
  );
}

function DeviceRow({
  device: { name, current, connected: online, enrolledAt, lastContactAt },
  only,
  open,
  onEdit,
  onRename,
  onRemove,
  canChange,
  problem,
}: {
  device: OwnDevice;
  only: boolean;
  open: 'rename' | 'remove' | null;
  onEdit: (mode: 'rename' | 'remove' | null) => void;
  onRename: (name: string) => void;
  onRemove: () => void;
  canChange: boolean;
  problem: string;
}) {
  const contact = online ? 'Connected' : `Last contact ${timeText(lastContactAt)}`;
  const leave = current ? 'Sign out' : 'Remove';

  return (
    <ItemRow
      as="li"
      leading={<Icon name="devices" />}
      title={
        <>
          {name}
          {current && <Tag>This device</Tag>}
        </>
      }
      meta={`${contact} · Signed in ${timeText(enrolledAt)}`}
      trailing={
        <>
          <Button
            hidden={!!open}
            disabled={!canChange}
            aria-label={`Rename ${name}`}
            onClick={() => onEdit('rename')}
          >
            Rename
          </Button>
          <Button
            variant="danger"
            hidden={!!open}
            disabled={!canChange}
            aria-label={current ? undefined : `Remove ${name}`}
            onClick={() => onEdit('remove')}
          >
            {leave}
          </Button>
        </>
      }
      below={
        // Only with content: an empty line would still take the gap of the row.
        (open || problem) && (
          <>
            {open === 'rename' && (
              <RenameForm
                name={name}
                canSave={canChange}
                onSave={onRename}
                onCancel={() => onEdit(null)}
              />
            )}
            {open === 'remove' && (
              <InlineConfirm
                label={leave}
                tone="danger"
                confirmLabel={leave}
                confirmDisabled={!canChange}
                onConfirm={onRemove}
                onCancel={() => onEdit(null)}
              >
                {removalText(name, current, only)}
              </InlineConfirm>
            )}
            <ErrorMessage>{problem}</ErrorMessage>
          </>
        )
      }
    />
  );
}

/** The new name is a draft of the form until it is saved. */
function RenameForm({
  name,
  canSave,
  onSave,
  onCancel,
}: {
  name: string;
  canSave: boolean;
  onSave: (name: string) => void;
  onCancel: () => void;
}) {
  const [newName, setNewName] = useState(name);
  return (
    <form
      className="line"
      onSubmit={(event) => {
        event.preventDefault();
        onSave(newName);
      }}
    >
      <TextField
        label="New name"
        value={newName}
        onChange={({ target }) => setNewName(target.value)}
        maxLength={64}
        autoFocus
        required
      />
      <Button type="submit" variant="primary" disabled={!canSave}>
        Save
      </Button>
      <Button onClick={onCancel}>Cancel</Button>
    </form>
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

/**
 * The devices page: fetches the devices only while it is shown, and does one change at a time. A
 * code for a new device lives only as long as it is valid and the page is shown.
 */
export function DevicesPage({
  client,
  devices,
  connected,
}: {
  client: Client;
  devices: readonly OwnDevice[] | null;
  connected: boolean;
}) {
  useEffect(() => client.watchDevices(), [client]);
  const { busy, problem, run } = useAction();
  const [problemAt, setProblemAt] = useState<string | null>(null);
  const [editing, setEditing] = useState<Editing>(null);
  const [offer, setOffer] = useState<Offer | null>(null);
  const [copied, setCopied] = useState<boolean | null>(null);

  useEffect(() => {
    if (!offer) {
      return;
    }
    const timer = setTimeout(() => setOffer(null), offer.code.secondsLeft * 1000);
    return () => clearTimeout(timer);
  }, [offer]);

  /** Closes what was open at a device, unless something else has been opened meanwhile. */
  const done = (was: NonNullable<Editing>) =>
    setEditing((now) => (now?.id === was.id && now.mode === was.mode ? null : now));
  const change = (at: string, work: () => Promise<unknown>) => {
    setProblemAt(at);
    void run(work);
  };

  return (
    <DevicesView
      devices={devices}
      editing={editing}
      onEdit={setEditing}
      onRename={(id, name) =>
        change(id, () => client.renameDevice(id, name).then(() => done({ id, mode: 'rename' })))
      }
      onRemove={({ id, current }) =>
        change(id, () =>
          current
            ? client.signOut()
            : client.removeDevice(id).then(() => done({ id, mode: 'remove' })),
        )
      }
      canChange={connected && !busy}
      problemAt={problemAt}
      problem={problem}
      offer={offer}
      copied={copied}
      onAdd={() =>
        change('add', async () => {
          const known = new Set((devices ?? []).map(({ id }) => id));
          setCopied(null);
          setOffer({ code: await client.createCode(), known });
        })
      }
      onCopy={() => {
        if (offer) {
          client.copy(offer.code.url).then(
            () => setCopied(true),
            () => setCopied(false),
          );
        }
      }}
      onCloseOffer={() => setOffer(null)}
    />
  );
}
