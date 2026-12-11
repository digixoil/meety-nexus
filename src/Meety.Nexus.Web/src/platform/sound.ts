import type { Sound } from '../app';
import { samplesOf, tones } from './tones';

type ToneName = keyof typeof tones;

/** Sound in a browser. Most browsers allow it only after a click or a key on the page. */
export class BrowserSound implements Sound {
  ready = false;
  readonly possible = 'AudioContext' in window;
  readonly #listeners = new Set<() => void>();
  readonly #buffers = new Map<ToneName, AudioBuffer>();
  #context: AudioContext | null = null;
  #playing = 0;

  constructor() {
    if (!this.possible) {
      return;
    }
    const unlock = () => {
      void this.unlock().then(() => {
        if (this.ready) {
          gestures.forEach((gesture) => window.removeEventListener(gesture, unlock, true));
        }
      });
    };
    const gestures = ['pointerup', 'keydown', 'click'];
    gestures.forEach((gesture) => window.addEventListener(gesture, unlock, true));
    unlock(); // Some people have allowed sound for this address.
  }

  onReady(listener: () => void) {
    this.#listeners.add(listener);
    return () => this.#listeners.delete(listener);
  }

  async unlock() {
    if (!this.possible) {
      return;
    }
    this.#context ??= new AudioContext();
    // Where it is not allowed, some browsers refuse and others keep this waiting until it is.
    await this.#context.resume().catch(() => undefined);
    if (this.#context.state !== 'running') {
      return;
    }
    if (!this.ready) {
      this.ready = true;
      this.#listeners.forEach((listener) => listener());
    }
    this.#rest();
  }

  async play(name: ToneName, signal: AbortSignal, once = false) {
    this.#playing++; // Nobody puts it to rest meanwhile.
    await this.unlock();
    const context = this.#context;
    if (!context || context.state !== 'running' || signal.aborted) {
      this.#ended();
      return false;
    }
    const source = context.createBufferSource();
    source.buffer = this.#buffer(context, name);
    source.loop = !once;
    source.connect(context.destination);
    const stop = () => source.stop();
    source.onended = () => {
      signal.removeEventListener('abort', stop);
      source.disconnect();
      this.#ended();
    };
    source.start();
    signal.addEventListener('abort', stop);
    return true;
  }

  #ended() {
    this.#playing--;
    this.#rest();
  }

  /** A context that runs keeps the sound device busy, also when nothing is heard. */
  #rest() {
    if (this.#playing === 0) {
      void this.#context?.suspend().catch(() => undefined);
    }
  }

  #buffer(context: AudioContext, name: ToneName) {
    let buffer = this.#buffers.get(name);
    if (!buffer) {
      const samples = samplesOf(tones[name], context.sampleRate);
      buffer = context.createBuffer(1, samples.length, context.sampleRate);
      buffer.copyToChannel(samples, 0);
      this.#buffers.set(name, buffer);
    }
    return buffer;
  }
}
