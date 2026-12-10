import { ApiError, waitAfter } from '../protocol';

/** Until it succeeds. Only a refusal that another attempt cannot change ends it earlier. */
export async function repeat(
  signal: AbortSignal,
  random: () => number,
  work: () => Promise<void>,
): Promise<void> {
  for (let failures = 1; !signal.aborted; failures++) {
    try {
      await work();
      return;
    } catch (error) {
      if (!(error instanceof ApiError)) {
        throw error;
      }
      if (error.signedOut || error.status === 404) {
        return;
      }
      await pause(Math.max(waitAfter(failures, random), error.retryAfter), signal);
    }
  }
}

export const pause = (time: number, signal: AbortSignal) =>
  new Promise<void>((resolve) => {
    const done = () => {
      clearTimeout(timer);
      signal.removeEventListener('abort', done);
      resolve();
    };
    const timer = setTimeout(done, time);
    signal.addEventListener('abort', done);
  });

/** Resolves when somebody can see the page, or when `signal` ends the waiting. */
export const untilVisible = (
  platform: { isVisible(): boolean; onVisible(listener: () => void): () => void },
  signal: AbortSignal,
) =>
  new Promise<void>((resolve) => {
    if (platform.isVisible() || signal.aborted) {
      resolve();
      return;
    }
    const done = () => {
      forget();
      signal.removeEventListener('abort', done);
      resolve();
    };
    const forget = platform.onVisible(done);
    signal.addEventListener('abort', done);
  });
