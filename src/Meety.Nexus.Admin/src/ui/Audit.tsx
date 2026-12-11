import { useCallback, useState } from 'react';
import type { AuditEntry, AuditFilter, Session } from '../api';
import { useAction, useLoaded } from './hooks';
import { Field, PageTitle, ProblemLine } from './parts';
import { aboutText, actionTexts, exactTimeText, whoText } from './texts';

export function Audit({ session, user }: { session: Session; user: string | null }) {
  const [filter, setFilter] = useState<AuditFilter>({ user: user ?? undefined });
  const load = useCallback(
    (signal: AbortSignal) => session.requests.audit(filter, signal),
    [session, filter],
  );
  const { value, problem, reload } = useLoaded(session, load);
  const change = (part: AuditFilter) => setFilter((before) => ({ ...before, ...part }));
  return (
    <main>
      <PageTitle>Audit records</PageTitle>
      <div className="line">
        <label>
          Action
          <select
            value={filter.action ?? ''}
            onChange={(event) => change({ action: event.target.value })}
          >
            <option value="">All</option>
            {Object.entries(actionTexts).map(([action, text]) => (
              <option key={action} value={action}>
                {text}
              </option>
            ))}
          </select>
        </label>
        <Field
          label="From"
          type="datetime-local"
          onChange={(event) => change({ from: iso(event.target.value) })}
        />
        <Field
          label="Before"
          type="datetime-local"
          onChange={(event) => change({ to: iso(event.target.value) })}
        />
        <button onClick={reload}>Refresh</button>
      </div>
      {user && (
        <p>
          Only about one user. <a href="#/audit">Show all</a>
        </p>
      )}
      <ProblemLine text={problem} />
      {value ? (
        <Records
          key={`${JSON.stringify(filter)}${value.records[0]?.id}`}
          session={session}
          filter={filter}
          first={value}
        />
      ) : (
        !problem && <p>Loading…</p>
      )}
    </main>
  );
}

/** The time in the field is the one of this computer. */
const iso = (local: string) => (local ? new Date(local).toISOString() : undefined);

function Records({
  session,
  filter,
  first,
}: {
  session: Session;
  filter: AuditFilter;
  first: { records: AuditEntry[]; more: boolean };
}) {
  const [older, setOlder] = useState<{ records: AuditEntry[]; more: boolean }>();
  const { busy, problem, run } = useAction(session);
  const records = [...first.records, ...(older?.records ?? [])];
  const last = records.at(-1);
  if (!last) {
    return <p>No records found.</p>;
  }
  return (
    <section className="card">
      <table>
        <thead>
          <tr>
            <th>Time</th>
            <th>Who</th>
            <th>Action</th>
            <th>About</th>
          </tr>
        </thead>
        <tbody>
          {records.map((entry) => (
            <tr key={entry.id}>
              <td>{exactTimeText(entry.at)}</td>
              <td>{whoText(entry)}</td>
              <td>
                {actionTexts[entry.action]}
                {!entry.succeeded && <span className="problem"> (refused)</span>}
              </td>
              <td>{aboutText(entry)}</td>
            </tr>
          ))}
        </tbody>
      </table>
      <ProblemLine text={problem} />
      {(older ?? first).more && (
        <button
          disabled={busy}
          onClick={() =>
            void run(async () => {
              const next = await session.requests.audit({ ...filter, before: last.id });
              setOlder({ records: [...(older?.records ?? []), ...next.records], more: next.more });
            })
          }
        >
          Older
        </button>
      )}
    </section>
  );
}
