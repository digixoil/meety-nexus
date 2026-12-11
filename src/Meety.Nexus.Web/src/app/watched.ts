import { repeat } from './work';

/** Something that only the server knows. While somebody looks at it, it is fetched again whenever the
 * revision of the user has grown. */
export class Watched<T> {
  readonly #fetch: (signal: AbortSignal) => Promise<T>;
  readonly #random: () => number;
  readonly #changed: (value: T | null) => void;
  #watchers = 0;
  #revision: number | null = null;
  /** For which the value was fetched. */
  #fetched: number | null = null;
  #loading = new AbortController();

  constructor(
    fetch: (signal: AbortSignal) => Promise<T>,
    random: () => number,
    changed: (value: T | null) => void,
  ) {
    this.#fetch = fetch;
    this.#random = random;
    this.#changed = changed;
  }

  /** @returns what ends the watching. */
  watch() {
    this.#watchers++;
    this.#look();
    return () => {
      this.#watchers--;
      this.#look();
    };
  }

  /** @param revision `null` without a connection. The last value stays. */
  follow(revision: number | null) {
    this.#revision = revision;
    this.#look();
  }

  /** For another user. */
  forget() {
    this.#loading.abort();
    this.#revision = null;
    this.#fetched = null;
    this.#changed(null);
  }

  #look() {
    const wanted = this.#watchers > 0 ? this.#revision : null;
    if (wanted === this.#fetched) {
      return;
    }
    this.#loading.abort();
    this.#fetched = wanted;
    if (wanted === null) {
      return;
    }
    const { signal } = (this.#loading = new AbortController());
    void repeat(signal, this.#random, async () => {
      const value = await this.#fetch(signal);
      if (!signal.aborted) {
        this.#changed(value);
      }
    });
  }
}
