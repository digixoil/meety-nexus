import { useCallback, useEffect, useState, useSyncExternalStore } from 'react';
import { Refused, type Session } from '../api';

const problemText = (error: unknown) =>
  error instanceof Error ? error.message : 'Something went wrong.';

/** Runs one change at a time and keeps what went wrong until the next attempt. */
export function useAction(session: Session) {
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');

  const run = useCallback(
    async (work: () => Promise<unknown>) => {
      setBusy(true);
      setProblem('');
      try {
        await session.run(work);
        return true;
      } catch (error) {
        setProblem(problemText(error));
        return false;
      } finally {
        setBusy(false);
      }
    },
    [session],
  );

  return { busy, problem, run };
}

const retryAfter = 5_000;

/** Fetches something for a page. If Nexus does not answer, the last value stays and it is fetched again.
 * @param load Memoized: another function means another thing.
 * @param every Fetch again after so many milliseconds, while somebody can see the page. */
export function useLoaded<T>(
  session: Session,
  load: (signal: AbortSignal) => Promise<T>,
  every?: number,
) {
  const [loaded, setLoaded] = useState<{ load: unknown; value: T | null; problem: string }>();
  const [round, setRound] = useState(0);

  useEffect(() => {
    const stop = new AbortController();
    const { signal } = stop;
    let timer: ReturnType<typeof setTimeout> | undefined;

    const look = async () => {
      clearTimeout(timer);
      if (document.hidden) {
        return; // visibilitychange goes on.
      }
      let again = every;
      try {
        const value = await session.run(() => load(signal));
        if (!signal.aborted) {
          setLoaded({ load, value, problem: '' });
        }
      } catch (error) {
        if (signal.aborted) {
          return;
        }
        const refused = error instanceof Refused;
        again = refused ? every : retryAfter;
        setLoaded((before) => ({
          load,
          value: before?.load === load && !refused ? before.value : null,
          problem: refused ? problemText(error) : '', // The notice above the page says it.
        }));
      }
      if (again !== undefined && !signal.aborted) {
        timer = setTimeout(() => void look(), again);
      }
    };

    void look();
    const shown = () => void (document.hidden || look());
    document.addEventListener('visibilitychange', shown);
    return () => {
      stop.abort();
      clearTimeout(timer);
      document.removeEventListener('visibilitychange', shown);
    };
  }, [session, load, every, round]);

  const current = loaded?.load === load ? loaded : undefined;
  return {
    value: current?.value ?? null,
    problem: current?.problem ?? '',
    reload: useCallback(() => setRound((before) => before + 1), []),
  };
}

const followAddress = (listener: () => void) => {
  window.addEventListener('hashchange', listener);
  return () => window.removeEventListener('hashchange', listener);
};

/** @returns the parts of an address like `#/users/{id}`. */
export function useRoute() {
  const hash = useSyncExternalStore(followAddress, () => location.hash);
  const [path = '', search = ''] = hash.replace(/^#\/?/, '').split('?');
  return { parts: path.split('/').filter(Boolean), query: new URLSearchParams(search) };
}
