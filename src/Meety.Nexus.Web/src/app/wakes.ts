import { ApiError, type WakeApi } from '../protocol';
import type { Push } from './platform';

/** Whether the server wakes this browser for calls while no page of Nexus is open.
 * `impossible`: the browser or the server cannot; `homeScreen`: only after adding Nexus to the
 * Home Screen; `blocked`: the browser blocks notifications from Nexus. */
export type WakeState = 'impossible' | 'homeScreen' | 'blocked' | 'off' | 'on';

const provider = 'web-push';
const taken = 'urn:meety-nexus:registration-taken';

/** Keeps the subscription of this browser and its registration on the server in agreement. It is a
 * decision for this device only, not a setting of the user: the registration on the server is its only
 * evidence. A subscription belongs to the browser and may be left over from another sign-in, so it never
 * turns the switch on by itself.
 *
 * Changes run one after the other, so that a late one cannot undo a later decision. */
export class Wakes {
  readonly #api: WakeApi | undefined;
  readonly #push: Push | undefined;
  readonly #show: (state: WakeState) => void;
  #key: string | null = null;
  #queue: Promise<unknown> = Promise.resolve();

  constructor(api: WakeApi | undefined, push: Push | undefined, show: (state: WakeState) => void) {
    this.#api = api;
    this.#push = push;
    this.#show = show;
  }

  /** After the start: what the server offers and what this browser has, made to agree. */
  follow(signal: AbortSignal) {
    return this.#run(() => this.#follow(signal));
  }

  async #follow(signal: AbortSignal) {
    const api = this.#api;
    const push = this.#push;
    const offered =
      api && push ? (await api.providers(signal)).find((one) => one.id === provider) : undefined;
    const key = offered?.options.applicationServerKey;
    if (!api || !push || !offered || !key || signal.aborted) {
      this.#show('impossible');
      return;
    }
    this.#key = key;
    if (push.state !== 'possible') {
      this.#show(push.state);
      return;
    }
    const current = await push.current();
    if (!offered.registered || !current) {
      if (offered.registered) {
        await api.remove(provider, signal); // The browser has forgotten it.
      }
      this.#show('off'); // A subscription without a registration waits for the person's choice.
      return;
    }
    // A new key of the server makes the old subscription useless.
    const subscription = current.key === key ? current.subscription : await this.#renew(push, key);
    await this.#register(api, push, key, subscription, signal);
    this.#show('on');
  }

  /** Call this directly in a click: the browser asks the person at once. */
  async turnOn() {
    const api = this.#api;
    const push = this.#push;
    const key = this.#key;
    if (!api || !push || !key) {
      return;
    }
    try {
      const subscription = push.subscribe(key);
      await this.#run(async () => {
        await this.#register(api, push, key, await subscription);
        this.#show('on');
      });
    } catch (error) {
      const { state } = push;
      this.#show(state === 'possible' ? 'off' : state);
      if (state === 'possible') {
        throw error; // A refusal of the person shows as `blocked` instead.
      }
    }
  }

  turnOff() {
    return this.#run(async () => {
      await this.#api?.remove(provider);
      await this.#push?.unsubscribe();
      this.#show('off');
    });
  }

  /** Signing out has removed the registration on the server. The subscription goes too, and so do the
   * calls that the browser still shows, so that the next person on this browser starts without them. */
  forget() {
    this.#key = null;
    this.#show('impossible');
    void this.#run(async () => {
      await this.#push?.settle(null);
      await this.#push?.unsubscribe();
    }).catch(() => undefined);
  }

  #run<T>(work: () => Promise<T>) {
    const done = this.#queue.then(work, work);
    this.#queue = done.catch(() => undefined);
    return done;
  }

  async #register(
    api: WakeApi,
    push: Push,
    key: string,
    subscription: unknown,
    signal?: AbortSignal,
  ) {
    try {
      await api.register(provider, subscription, signal);
    } catch (error) {
      if (!(error instanceof ApiError && error.type === taken)) {
        throw error;
      }
      // Another user's device still has this subscription. A new one belongs to nobody yet.
      await api.register(provider, await this.#renew(push, key), signal);
    }
  }

  async #renew(push: Push, key: string) {
    await push.unsubscribe();
    return push.subscribe(key);
  }
}
