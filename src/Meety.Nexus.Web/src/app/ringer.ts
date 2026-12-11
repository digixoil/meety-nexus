import type { Call } from '../protocol';
import type { Platform, RingTone } from './platform';
import type { Ringing } from './settings';

/** Plays the tone for the present call: for the called person until somebody answers, for the caller
 * while it rings at the other end. In one page of the browser only; if that one is closed, another
 * one goes on. */
export class Ringer {
  readonly #platform: Platform;
  #playing: { what: string; stop: AbortController } | null = null;
  #deadline: ReturnType<typeof setTimeout> | undefined;
  #preview = new AbortController();
  /** The last call that was heard from this page. */
  #heard: string | null = null;
  readonly #listeners = new Set<() => void>();

  constructor(platform: Platform) {
    this.#platform = platform;
  }

  /** @param ringing `null` until the settings are known: nobody who wants silence shall be startled.
   * @param silenced The call that shall not be heard any more. */
  follow(call: Call | null, ringing: Ringing | null, silenced: string | null) {
    const tone = call && this.#toneFor(call, ringing, silenced);
    const what = tone ? `${call.id} ${tone}` : null;
    clearTimeout(this.#deadline);
    if (what !== (this.#playing?.what ?? null)) {
      this.stop();
      if (call && tone && what) {
        const stop = new AbortController();
        this.#playing = { what, stop };
        void this.#play(call.id, tone, stop.signal);
      }
    }
    if (tone && call.endsAt !== null) {
      // Without a connection nobody says that the call is over.
      this.#deadline = setTimeout(() => this.stop(), call.endsAt - performance.now());
    }
  }

  stop() {
    clearTimeout(this.#deadline);
    this.#preview.abort();
    this.#playing?.stop.abort();
    this.#playing = null;
  }

  /** Once, to choose a tone. */
  async preview(tone: RingTone) {
    this.#preview.abort();
    const { signal } = (this.#preview = new AbortController());
    await this.#platform.sound.play(tone, signal, true);
  }

  /** Resolves when the call is heard from this page, or when `signal` ends the waiting. */
  untilHeard(call: string, signal: AbortSignal) {
    return new Promise<void>((resolve) => {
      const check = () => {
        if (this.#heard === call || signal.aborted) {
          this.#listeners.delete(check);
          signal.removeEventListener('abort', check);
          resolve();
        }
      };
      this.#listeners.add(check);
      signal.addEventListener('abort', check);
      check();
    });
  }

  #toneFor(call: Call, ringing: Ringing | null, silenced: string | null) {
    if (call.endsAt !== null && call.endsAt <= performance.now()) {
      return null;
    }
    if (call.role === 'caller') {
      return call.state === 'ringing' ? 'waiting' : null;
    }
    // Whoever has the page that becomes the meeting has accepted already.
    const rings = ['connecting', 'ringing'].includes(call.state) && !this.#platform.becomesMeeting;
    return rings && ringing?.sound && silenced !== call.id ? ringing.tone : null;
  }

  async #play(call: string, tone: RingTone | 'waiting', signal: AbortSignal) {
    const { sound } = this.#platform;
    // A page that is not allowed to play must not keep the others from it.
    await until(
      signal,
      () => sound.ready,
      (listener) => sound.onReady(listener),
    );
    if (signal.aborted) {
      return;
    }
    await this.#platform.alone('nexus-ringing', signal, async () => {
      if (signal.aborted || !(await sound.play(tone, signal))) {
        return;
      }
      this.#heard = call;
      [...this.#listeners].forEach((listener) => listener());
      await until(signal, () => false);
    });
  }
}

/** Resolves when `done` says so after a change, or when `signal` ends the waiting. */
const until = (
  signal: AbortSignal,
  done: () => boolean,
  onChange: (listener: () => void) => () => void = () => () => undefined,
) =>
  new Promise<void>((resolve) => {
    const check = () => {
      if (done() || signal.aborted) {
        forget();
        signal.removeEventListener('abort', check);
        resolve();
      }
    };
    const forget = onChange(check);
    signal.addEventListener('abort', check);
    check();
  });
