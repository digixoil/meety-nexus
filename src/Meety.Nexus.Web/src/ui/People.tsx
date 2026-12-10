import { useEffect, useState } from 'react';
import type { Client, Person } from '../app';
import { problemText } from './texts';
import { useAction } from './useAction';

const shortest = 2;
const typingPause = 250;

export function People({ client, connected }: { client: Client; connected: boolean }) {
  const [text, setText] = useState('');
  const [found, setFound] = useState<{ people: Person[]; problem: string } | null>(null);
  const { busy, problem, run } = useAction();
  const wanted = text.trim();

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

  const result = wanted.length < shortest ? null : found;
  return (
    <section className="card">
      <label>
        Find people
        <input type="search" value={text} onChange={(event) => setText(event.target.value)} />
      </label>
      <p className="problem" role="alert">
        {problem || result?.problem}
      </p>
      {result && !result.problem && result.people.length === 0 && <p>Nobody found</p>}
      <ul className="people">
        {result?.people.map((person) => (
          <li key={person.id}>
            <span>
              {person.displayName} <small>{person.loginName}</small>
            </span>
            {(['audio', 'video'] as const).map((type) => (
              <button
                key={type}
                disabled={busy || !connected}
                aria-label={`${type === 'audio' ? 'Audio' : 'Video'} call to ${person.displayName}`}
                onClick={() => void run(() => client.call(person.id, type))}
              >
                {type === 'audio' ? 'Audio' : 'Video'}
              </button>
            ))}
          </li>
        ))}
      </ul>
    </section>
  );
}
