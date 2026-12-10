import { ApiError, type Api, type HistoryPage, type PastCall } from '../protocol';
import type { Platform } from './platform';
import { repeat, untilVisible } from './work';

export interface HistoryState {
  missedOnly: boolean;
  /** Newest first. `null` until the first answer. */
  calls: readonly PastCall[] | null;
  /** There are older ones. */
  more: boolean;
  /** Missed calls that this user has not seen on any device. */
  unseen: number;
  /** The calls to point out as new: until the user comes back to the page the next time. */
  fresh: ReadonlySet<string>;
}

export const noHistory: HistoryState = {
  missedOnly: false,
  calls: null,
  more: false,
  unseen: 0,
  fresh: new Set(),
};

/** The calls that are over. The server is asked again whenever something has changed. */
export class History {
  readonly #api: Api;
  readonly #platform: Platform;
  readonly #random: () => number;
  readonly #changed: (state: HistoryState) => void;
  #state = noHistory;
  /** Of the calls on the screen. */
  #revision: number | null = null;
  /** New calls of which the server knows that they have been seen. */
  #told = new Set<string>();
  #loading = new AbortController();

  constructor(
    api: Api,
    platform: Platform,
    random: () => number,
    changed: (state: HistoryState) => void,
  ) {
    this.#api = api;
    this.#platform = platform;
    this.#random = random;
    this.#changed = changed;
  }

  /** Fetches the newest calls until that succeeds, and reports that the user has seen them as soon
   * as somebody can see the page. */
  refresh() {
    this.stop();
    const { signal } = (this.#loading = new AbortController());
    const { missedOnly } = this.#state;
    void repeat(signal, this.#random, async () => {
      const page = await this.#api.history({ missedOnly }, signal);
      if (signal.aborted) {
        return;
      }
      this.#show(page);
      if (page.newMissed === 0) {
        return;
      }
      await untilVisible(this.#platform, signal);
      if (signal.aborted) {
        return;
      }
      // Refused if something has changed. Then the next refresh is on its way.
      const { refused, revision } = await this.#api.historySeen(page.revision, signal);
      if (refused === null && !signal.aborted) {
        page.calls.filter((call) => call.new).forEach((call) => this.#told.add(call.id));
        this.#revision = revision;
        this.#update({ unseen: 0 });
      }
    });
  }

  /** The calls stay on the screen, but nothing is fetched or reported. */
  stop() {
    this.#loading.abort();
  }

  /** For another user. */
  forget() {
    this.stop();
    this.#revision = null;
    this.#told.clear();
    this.#state = noHistory;
  }

  /** The user has come back to the page: what they saw the last time is not new any more. */
  seenAgain() {
    const fresh = [...this.#state.fresh].filter((id) => !this.#told.has(id));
    this.#told.clear();
    this.#update({ fresh: new Set(fresh) });
  }

  filter(missedOnly: boolean) {
    if (missedOnly !== this.#state.missedOnly) {
      this.#update({ missedOnly, calls: null, more: false });
      this.refresh();
    }
  }

  async older() {
    const { missedOnly, calls } = this.#state;
    const before = calls?.at(-1)?.id;
    if (!before) {
      return;
    }
    const page = await this.#api.history({ missedOnly, before });
    const now = this.#state;
    if (now.missedOnly === missedOnly && now.calls?.at(-1)?.id === before) {
      this.#update({ calls: [...now.calls, ...page.calls], more: page.more });
    }
  }

  /** Only what is on the screen: if a call has come meanwhile, it fails and shows that call. */
  async clear() {
    if (this.#revision === null) {
      return;
    }
    const { refused } = await this.#api.clearHistory(this.#revision);
    if (refused === null) {
      this.#update({ calls: [], more: false, unseen: 0, fresh: new Set() });
    }
    this.refresh();
    if (refused !== null) {
      throw new ApiError(409, refused);
    }
  }

  #show(page: HistoryPage) {
    const { calls, more, fresh } = this.#state;
    this.#revision = page.revision;
    // Older calls that are on the screen already stay there, if nothing is missing between.
    const last = page.calls.at(-1)?.id;
    const known = page.more ? (calls ?? []).findIndex((call) => call.id === last) : -1;
    this.#update({
      calls: known < 0 ? page.calls : [...page.calls, ...(calls ?? []).slice(known + 1)],
      more: known < 0 ? page.more : more,
      unseen: page.newMissed,
      fresh: new Set([
        ...[...fresh].filter((id) => this.#told.has(id)),
        ...page.calls.filter((call) => call.new).map((call) => call.id),
      ]),
    });
  }

  #update(change: Partial<HistoryState>) {
    this.#state = { ...this.#state, ...change };
    this.#changed(this.#state);
  }
}
