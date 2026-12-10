import { useCallback, useState } from 'react';
import { problemText } from './texts';

/** Runs one thing at a time and keeps what went wrong until the next attempt. */
export function useAction() {
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');

  const run = useCallback(async (work: () => Promise<unknown>) => {
    setBusy(true);
    setProblem('');
    try {
      await work();
    } catch (error) {
      setProblem(problemText(error));
    } finally {
      setBusy(false);
    }
  }, []);

  return { busy, problem, run };
}
