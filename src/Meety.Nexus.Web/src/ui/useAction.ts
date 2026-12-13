import { useCallback, useRef, useState } from 'react';
import { problemText } from './texts';

/**
 * One action at a time: while one runs, further attempts are ignored, so that a double click never
 * asks twice. The work starts inside the call of `run`, so a click may open windows or play sound.
 * What went wrong stays until the next attempt.
 */
export function useAction() {
  const running = useRef(false);
  const [busy, setBusy] = useState(false);
  const [problem, setProblem] = useState('');

  const run = useCallback(async (work: () => Promise<unknown>) => {
    if (running.current) {
      return;
    }
    running.current = true;
    setBusy(true);
    setProblem('');
    try {
      await work(); // Called before anything waits: still inside the click.
    } catch (error) {
      setProblem(problemText(error));
    } finally {
      running.current = false;
      setBusy(false);
    }
  }, []);

  return { busy, problem, run };
}
