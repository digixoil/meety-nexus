/** Which call somebody could notice from this page without looking at it. */
export class Noticed {
  #last: string | null = null;
  readonly #listeners = new Set<() => void>();

  /** It is heard, or the system shows it. */
  tell(call: string) {
    this.#last = call;
    [...this.#listeners].forEach((listener) => listener());
  }

  /** Resolves when this has been told of the call, or when `signal` ends the waiting. */
  until(call: string, signal: AbortSignal) {
    return new Promise<void>((resolve) => {
      const check = () => {
        if (this.#last === call || signal.aborted) {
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
}
