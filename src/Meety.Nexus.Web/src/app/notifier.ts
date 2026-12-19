import type { Call } from '../protocol';
import type { Noticed } from './noticed';
import type { Platform } from './platform';
import type { Ringing } from './settings';
import { until } from './work';

/** Lets the system show an incoming call, also while another program is in front. One page of the
 * browser does it; if that one is closed, another one goes on. */
export class Notifier {
  readonly #platform: Platform;
  readonly #noticed: Noticed;
  #ringing: Ringing | null = null;
  #shown: { call: string; stop: AbortController } | null = null;

  constructor(platform: Platform, noticed: Noticed) {
    this.#platform = platform;
    this.#noticed = noticed;
  }

  /** @param silenced The user knows of this call. */
  follow(call: Call | null, ringing: Ringing | null, silenced: string | null) {
    this.#ringing = ringing;
    const incoming =
      call?.role === 'recipient' &&
      ['connecting', 'notified', 'ringing'].includes(call.state) &&
      call.id !== silenced &&
      !this.#platform.becomesMeeting
        ? call
        : null;
    // What the service worker showed while the page was closed is out of date now, unless it still rings.
    void this.#platform.push?.settle(incoming?.id ?? null).catch(() => undefined);
    if (incoming?.id !== this.#shown?.call) {
      this.stop();
      if (incoming) {
        const stop = new AbortController();
        this.#shown = { call: incoming.id, stop };
        void this.#show(incoming, stop.signal);
      }
    }
  }

  stop() {
    this.#shown?.stop.abort();
    this.#shown = null;
  }

  async #show({ id, type, otherUser }: Call, signal: AbortSignal) {
    const { notifications, sound } = this.#platform;
    await until(
      signal,
      () => notifications.permission === 'granted', // Perhaps only during the call.
      (listener) => notifications.onChange(listener),
    );
    if (signal.aborted) {
      return;
    }
    await this.#platform.alone('nexus-notification', signal, async () => {
      // The sound of the system stands in for the own one where a page may not play.
      const silent = sound.ready || !this.#ringing?.sound;
      const shown = { call: id, name: otherUser.displayName, type, silent };
      // Shown late, when the call had already changed: nobody noticed this call through it.
      if (!signal.aborted && (await notifications.show(shown, signal)) && !signal.aborted) {
        this.#noticed.tell(id);
        await until(signal, () => false);
      }
    });
  }
}
