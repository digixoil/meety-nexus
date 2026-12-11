import { isOver, type ActionResult, type Call, type Situation } from './types';

/** Decides which answer may change what the user sees. Answers can arrive in any order, and the
 * versions of different calls cannot be compared; the user's revision can. */
export class CallOnScreen {
  #revision: number | null = null;
  #settingsVersion: number | null = null;
  #currentId: string | null = null;
  #call: Call | null = null;

  /** `null` until the first answer after `sync`. */
  get revision() {
    return this.#revision;
  }

  get settingsVersion() {
    return this.#settingsVersion;
  }

  /** The current call, or the last one until it is dismissed or another one takes its place. */
  get call() {
    return this.#call;
  }

  /** The call on the screen is no longer the current one, and nobody has said yet how it ended. */
  get unclear(): string | null {
    return this.#call && !this.#currentId && !isOver(this.#call) ? this.#call.id : null;
  }

  /** After `sync`: the next current state counts, whatever its revision is. A restored server can
   * have lower ones. */
  forgetRevision() {
    this.#revision = null;
  }

  isNews(revision: number) {
    return this.#revision === null || revision > this.#revision;
  }

  situation({ revision, settingsVersion, current }: Situation) {
    if (!this.isNews(revision)) {
      return;
    }
    this.#revision = revision;
    this.#settingsVersion = settingsVersion;
    this.#currentId = current?.id ?? null;
    this.#call = current ?? this.#call;
  }

  action(result: ActionResult) {
    this.situation(result);
    if (result.call) {
      this.one(result.call);
    }
  }

  /** A start can lead to a call that was over at once, for example because the other is busy. */
  started(result: ActionResult) {
    this.action(result);
    if (result.call && !this.#currentId) {
      this.#call = result.call;
    }
  }

  /** Says something about this one call only. */
  one(call: Call) {
    if (this.#call?.id === call.id && call.version >= this.#call.version) {
      this.#call = call;
    }
  }

  /** Removes a call that is over, or that does not exist any more. */
  dismiss(id: string) {
    if (this.#call?.id === id && this.#currentId !== id) {
      this.#call = null;
    }
  }
}
