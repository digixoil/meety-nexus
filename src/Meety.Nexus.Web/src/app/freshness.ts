/** Notices that the server has been updated since this page was loaded. The page comes from the server
 * and is not kept, so every new start has the new version; this is for a page that stays open, as an
 * installed app on a phone does for days. An update restarts the server, so the client asks again after
 * every new connection. */
export class Freshness {
  readonly #ask: (signal: AbortSignal) => Promise<string>;
  readonly #outdated: () => void;
  #loaded: string | null = null;
  #asking = false;

  constructor(ask: (signal: AbortSignal) => Promise<string>, outdated: () => void) {
    this.#ask = ask;
    this.#outdated = outdated;
  }

  async check(signal: AbortSignal) {
    if (this.#asking) {
      return;
    }
    this.#asking = true;
    try {
      const build = await this.#ask(signal);
      this.#loaded ??= build; // The first answer is the build that handed out this page.
      if (build !== this.#loaded && !signal.aborted) {
        this.#outdated();
      }
    } catch {
      // Asked again at the next connection.
    } finally {
      this.#asking = false;
    }
  }
}
