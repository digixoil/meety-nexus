import type { Platform, RingTone, Sound } from '../app';

/** Sound in memory: what is playing now, and what was played once. */
export class FakeSound implements Sound {
  possible = true;
  ready = true;
  playing: (RingTone | 'waiting')[] = [];
  once: RingTone[] = [];
  readonly #listeners = new Set<() => void>();

  onReady(listener: () => void) {
    this.#listeners.add(listener);
    return () => this.#listeners.delete(listener);
  }

  unlock() {
    this.ready = true;
    this.#listeners.forEach((listener) => listener());
    return Promise.resolve();
  }

  play(tone: RingTone | 'waiting', signal: AbortSignal, once = false) {
    if (once) {
      this.once.push(tone as RingTone);
    } else {
      this.playing.push(tone);
      signal.addEventListener('abort', () => this.playing.splice(this.playing.indexOf(tone), 1));
    }
    return Promise.resolve(true);
  }
}

/** Pages of one browser. Give several platforms the same one. */
export class FakeBrowser {
  readonly silence = new Set<(call: string) => void>();
  #last = Promise.resolve();

  alone(signal: AbortSignal, work: () => Promise<void>) {
    const turn = this.#last.then(() => (signal.aborted ? undefined : work()));
    this.#last = turn;
    return turn;
  }
}

export const fakePlatform = (
  rest: Partial<Platform> = {},
  sound: Sound = new FakeSound(),
  browser = new FakeBrowser(),
): Platform => ({
  deviceName: 'Chrome on Linux',
  isVisible: () => true,
  onVisible: () => () => undefined,
  onOnline: () => () => undefined,
  onWake: () => () => undefined,
  becomesMeeting: false,
  openMeetingPage: () => () => undefined,
  onCode: () => () => undefined,
  forgetCode: () => undefined,
  copy: () => Promise.resolve(),
  enter: () => undefined,
  leave: () => undefined,
  sound,
  alone: (_, signal, work) => browser.alone(signal, work),
  shareSilence: (call) => browser.silence.forEach((listener) => listener(call)),
  onSilence: (listener) => {
    browser.silence.add(listener);
    return () => browser.silence.delete(listener);
  },
  ...rest,
});
