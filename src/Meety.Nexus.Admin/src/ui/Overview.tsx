import type { CallState, MeetingRequestResult, OutcomeCount, Session, Status } from '../api';
import { useLoaded } from './hooks';
import { PageTitle, ProblemLine } from './parts';
import { durationText, notAvailable, sizeText, stateTexts, timeText } from './texts';

const every = 5_000;

export function Overview({ session }: { session: Session }) {
  const { value: status, problem } = useLoaded(session, session.requests.status, every);
  return (
    <main>
      <PageTitle>Overview</PageTitle>
      <ProblemLine text={problem} />
      {status ? <Parts status={status} /> : !problem && <p>Loading…</p>}
    </main>
  );
}

function Parts({ status: { server, database, accounts, calls, meety } }: { status: Status }) {
  return (
    <>
      <div className="tiles">
        <Part
          title="Nexus"
          good={server.ready}
          state={server.ready ? 'Ready' : 'Not ready: calls do not work'}
          values={[
            ['Version', `${server.version}${server.commit ? ` (${server.commit})` : ''}`],
            ['Running for', durationText(server.startedAt)],
            [
              'Processor',
              server.processorPercent === null ? notAvailable : `${server.processorPercent} %`,
            ],
            [
              'Memory',
              sizeText(server.memoryBytes) +
                (server.memoryLimitBytes === null
                  ? ''
                  : ` of ${sizeText(server.memoryLimitBytes)}`),
            ],
            ['Open event streams', server.openStreams],
          ]}
        />
        <Part
          title="Database"
          good={database !== null}
          state={database ? 'Answers' : notAvailable}
          values={
            database && [
              ['Answer time', `${database.answerMilliseconds} ms`],
              ['PostgreSQL', database.version],
              ['Size', sizeText(database.sizeBytes)],
              ['Connections', `${database.connections} of ${database.maxConnections}`],
              ['Checked', timeText(database.checkedAt)],
            ]
          }
        />
        <Part
          title="Meety"
          good={Boolean(meety?.reachable && meety.integrationApi !== false && !meety.updateTo)}
          state={
            !meety
              ? notAvailable
              : !meety.reachable
                ? 'Does not answer'
                : meety.integrationApi === false
                  ? 'Integration API is off'
                  : meety.updateTo
                    ? `Too old: update to ${meety.updateTo}`
                    : 'Answers'
          }
          values={
            meety && [
              ['Version', meety.version ?? notAvailable],
              [
                'Integration API',
                meety.integrationApi === null ? notAvailable : meety.integrationApi ? 'On' : 'Off',
              ],
              [
                'Last request',
                meety.lastRequest
                  ? `${requestTexts[meety.lastRequest.result]}, ${timeText(meety.lastRequest.at)}`
                  : 'None since the start',
              ],
              ['Checked', timeText(meety.checkedAt)],
            ]
          }
        />
        <Part
          title="Users and devices"
          state={accounts ? undefined : notAvailable}
          values={
            accounts && [
              ['Active users', accounts.users],
              ['Disabled users', accounts.disabledUsers],
              ['Devices', accounts.devices],
              ['Connected now', accounts.connectedDevices],
            ]
          }
        />
      </div>

      <section className="card" aria-labelledby="now">
        <h2 id="now">Calls now{calls && `: ${calls.currentCount}`}</h2>
        {!calls && <p>{notAvailable}</p>}
        {calls && calls.current.length > 0 && (
          <table>
            <thead>
              <tr>
                <th>From</th>
                <th>To</th>
                <th>Type</th>
                <th>State</th>
                <th>Started</th>
                <th>ID</th>
              </tr>
            </thead>
            <tbody>
              {calls.current.map((call) => (
                <tr key={call.id}>
                  <td>{call.caller}</td>
                  <td>{call.recipient}</td>
                  <td>{call.type === 'video' ? 'Video' : 'Audio'}</td>
                  <td>{stateTexts[call.state]}</td>
                  <td>{durationText(call.startedAt)} ago</td>
                  <td>
                    <code>{call.id}</code>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
        <small>Nexus does not know who is in a meeting, or how good sound and picture are.</small>
      </section>

      <section className="card" aria-labelledby="past">
        <h2 id="past">Calls that are over</h2>
        {calls ? <Outcomes day={calls.lastDay} week={calls.lastWeek} /> : <p>{notAvailable}</p>}
      </section>
    </>
  );
}

const requestTexts: Record<MeetingRequestResult, string> = {
  created: 'Meeting created',
  noFreeMeeting: 'No free meeting',
  unavailable: 'Failed',
};

function Part({
  title,
  state,
  good,
  values,
}: {
  title: string;
  state?: string;
  good?: boolean;
  values: (readonly [string, string | number])[] | null;
}) {
  return (
    <section className="card" aria-label={title}>
      <h2>{title}</h2>
      {state && <p className={good ? 'good' : 'problem'}>{state}</p>}
      {values && (
        <dl>
          {values.map(([name, value]) => (
            <div key={name}>
              <dt>{name}</dt>
              <dd>{value}</dd>
            </div>
          ))}
        </dl>
      )}
    </section>
  );
}

function Outcomes({ day, week }: { day: OutcomeCount[]; week: OutcomeCount[] }) {
  const count = (counts: OutcomeCount[], outcome: CallState) =>
    counts.find((one) => one.outcome === outcome)?.count ?? 0;
  const sum = (counts: OutcomeCount[]) => counts.reduce((all, one) => all + one.count, 0);
  return (
    <table className="numbers">
      <thead>
        <tr>
          <th>Outcome</th>
          <th>24 hours</th>
          <th>7 days</th>
        </tr>
      </thead>
      <tbody>
        {week.map(({ outcome }) => (
          <tr key={outcome}>
            <td>{stateTexts[outcome]}</td>
            <td>{count(day, outcome)}</td>
            <td>{count(week, outcome)}</td>
          </tr>
        ))}
      </tbody>
      <tfoot>
        <tr>
          <th>All</th>
          <td>{sum(day)}</td>
          <td>{sum(week)}</td>
        </tr>
      </tfoot>
    </table>
  );
}
