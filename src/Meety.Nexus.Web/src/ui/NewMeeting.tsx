import { useState } from 'react';
import { Button, ButtonLink, ErrorMessage, Switch, TextField } from '@meety-labs/ui';
import type { Client, Meeting, OwnAccount } from '../app';
import { Icon } from './icons';
import { addresses, ahead, periodText, planProblemText, planTimes, proposal } from './planning';
import { useAction } from './useAction';

/** A meeting without a call, now or for later: its link, to open it, pass it on or mail it. The link
 * stays only here. */
export function NewMeeting({
  client,
  connected,
  own,
}: {
  client: Client;
  connected: boolean;
  own: Pick<OwnAccount, 'email' | 'features'>;
}) {
  const { busy, problem, run } = useAction();
  const [meeting, setMeeting] = useState<Meeting | null>(null);
  const [planning, setPlanning] = useState(false);
  const [copied, setCopied] = useState<boolean | null>(null);
  const [day, setDay] = useState('');
  const [from, setFrom] = useState('');
  const [to, setTo] = useState('');
  const [mailMe, setMailMe] = useState(false);
  const [others, setOthers] = useState('');
  const canMailMe = own.features.email && own.email !== null;
  const canInvite = own.features.invitations;

  /** Times that still lie ahead stay as a draft; others give way to the next full hour. */
  const startPlanning = () => {
    const now = new Date();
    if (!ahead(day, from, to, now)) {
      const next = proposal(now);
      setDay(next.day);
      setFrom(next.from);
      setTo(next.to);
    }
    setPlanning(true);
  };

  /** Who is invited belongs to one meeting: the next plan starts without them. Times stay as a draft. */
  const forgetGuests = () => {
    setMailMe(false);
    setOthers('');
  };

  const create = (order: Parameters<Client['createMeeting']>[0]) =>
    void run(async () => {
      setCopied(null);
      setMeeting(await client.createMeeting(order));
      setPlanning(false);
      forgetGuests(); // only after success: a refused plan keeps what was typed
    });

  if (planning) {
    const plan = planTimes(day, from, to);
    const times = plan && 'startsAt' in plan ? plan : null;
    const nextDay =
      times && new Date(times.startsAt).getDate() !== new Date(times.endsAt).getDate();
    return (
      <form
        className="callpanel"
        aria-label="Plan a meeting"
        onSubmit={(event) => {
          event.preventDefault();
          if (times) {
            const invite = canInvite ? addresses(others) : [];
            create({ ...times, mailMe: canMailMe && mailMe, ...(invite.length ? { invite } : {}) });
          }
        }}
      >
        <TextField
          label="Day"
          type="date"
          required
          value={day}
          onChange={({ target }) => setDay(target.value)}
        />
        <div className="actions start">
          <TextField
            label="From"
            type="time"
            required
            value={from}
            onChange={({ target }) => setFrom(target.value)}
          />
          <TextField
            label="To"
            type="time"
            required
            value={to}
            onChange={({ target }) => setTo(target.value)}
          />
        </div>
        {canMailMe && (
          <label className="switchline">
            <Switch checked={mailMe} onChange={({ target }) => setMailMe(target.checked)} />
            Mail me the link
          </label>
        )}
        {canInvite && (
          <TextField
            label="Invite by e-mail"
            placeholder="name@example.com, …"
            value={others}
            onChange={({ target }) => setOthers(target.value)}
          />
        )}
        {nextDay && <p className="note">Ends the next day.</p>}
        <p className="note">The link works from 15 minutes before. It cannot be withdrawn.</p>
        <ErrorMessage>{plan && 'problem' in plan ? planProblemText(plan) : problem}</ErrorMessage>
        <div className="actions">
          <Button type="submit" variant="primary" disabled={!connected || busy || !times}>
            {busy ? 'Planning…' : 'Plan'}
          </Button>
          {/* While planning, the server may still create the meeting and mail it. */}
          <Button
            type="button"
            disabled={busy}
            onClick={() => {
              setPlanning(false);
              forgetGuests();
            }}
          >
            Cancel
          </Button>
        </div>
      </form>
    );
  }

  if (!meeting) {
    return (
      <>
        <div className="actions start">
          <Button
            icon={<Icon name="video" />}
            disabled={!connected || busy}
            onClick={() => create(undefined)}
          >
            {busy ? 'Creating…' : 'New meeting'}
          </Button>
          <Button icon={<Icon name="calendar" />} disabled={!connected} onClick={startPlanning}>
            Plan
          </Button>
        </div>
        <ErrorMessage>{problem}</ErrorMessage>
      </>
    );
  }
  const { url, startsAt, endsAt, mailedTo } = meeting;
  return (
    <section className="callpanel" aria-label="New meeting">
      <p role="status">
        {startsAt && endsAt ? `Planned: ${periodText(startsAt, endsAt)}` : 'The meeting is ready'}
      </p>
      <p className="note">Whoever has the link can enter.</p>
      {mailedTo && mailedTo.length > 0 && (
        <p className="note">Mail queued for {mailedTo.join(', ')}.</p>
      )}
      <ErrorMessage>{copied === false ? 'The link could not be copied.' : ''}</ErrorMessage>
      <div className="actions">
        <ButtonLink
          variant="primary"
          href={url}
          target="_blank"
          rel="noopener noreferrer"
          icon={<Icon name="external" />}
        >
          Open
        </ButtonLink>
        <Button
          onClick={() =>
            client.copy(url).then(
              () => setCopied(true),
              () => setCopied(false),
            )
          }
        >
          {copied ? 'Copied' : 'Copy link'}
        </Button>
        <Button onClick={() => setMeeting(null)}>Close</Button>
      </div>
    </section>
  );
}
