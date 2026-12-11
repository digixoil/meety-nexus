import { useEffect, useState } from 'react';
import type { Client, Contact, Person } from '../app';
import { problemText } from './texts';
import { useAction } from './useAction';

const shortest = 2;
const typingPause = 250;

/** Finds people, and shows those whom the user has chosen while nobody is searched. */
export function People({
  client,
  contacts,
  connected,
}: {
  client: Client;
  contacts: readonly Contact[] | null;
  connected: boolean;
}) {
  const [text, setText] = useState('');
  const [found, setFound] = useState<{ people: Person[]; problem: string } | null>(null);
  const { busy, problem, run } = useAction();
  const wanted = text.trim();
  useEffect(() => client.watchContacts(), [client]);

  useEffect(() => {
    if (wanted.length < shortest) {
      return;
    }
    const stop = new AbortController();
    const show = (result: { people: Person[]; problem: string }) => {
      if (!stop.signal.aborted) {
        setFound(result);
      }
    };
    const timer = setTimeout(() => {
      client.search(wanted, stop.signal).then(
        (people) => show({ people, problem: '' }),
        (error: unknown) => show({ people: [], problem: problemText(error) }),
      );
    }, typingPause);
    return () => {
      clearTimeout(timer);
      stop.abort();
    };
  }, [client, wanted]);

  const searching = wanted.length >= shortest;
  const result = searching ? found : null;
  const chosen = new Set(contacts?.map(({ id }) => id));
  const shown: readonly (Person & { canCall?: boolean })[] = searching
    ? (result?.people ?? [])
    : (contacts ?? []);
  return (
    <section className="card" aria-labelledby="people">
      <h2 id="people">People</h2>
      <label>
        Find people
        <input type="search" value={text} onChange={(event) => setText(event.target.value)} />
      </label>
      <p className="problem" role="alert">
        {problem || result?.problem}
      </p>
      {result && !result.problem && shown.length === 0 && <p>Nobody found</p>}
      {!searching && contacts?.length === 0 && <p>Mark people with ☆ to see them here.</p>}
      <ul className="people">
        {shown.map(({ id, displayName, loginName, canCall = true }) => {
          const isChosen = chosen.has(id);
          return (
            <li key={id}>
              <button
                className="star"
                disabled={busy || !connected || !contacts}
                aria-label={`${displayName} in my list`}
                aria-pressed={isChosen}
                onClick={() =>
                  void run(() => (isChosen ? client.removeContact(id) : client.addContact(id)))
                }
              >
                {isChosen ? '★' : '☆'}
              </button>
              <span>
                {displayName} <small>{loginName}</small>
              </span>
              {canCall &&
                (['audio', 'video'] as const).map((type) => (
                  <button
                    key={type}
                    disabled={busy || !connected}
                    aria-label={`${type === 'audio' ? 'Audio' : 'Video'} call to ${displayName}`}
                    onClick={() => void run(() => client.call(id, type))}
                  >
                    {type === 'audio' ? 'Audio' : 'Video'}
                  </button>
                ))}
            </li>
          );
        })}
      </ul>
    </section>
  );
}
