import type { Notifications, ShownCall } from '../app';

/** Browsers offer them only with HTTPS or on `localhost`. Those on Android have the interface, but
 * refuse it to a page without a service worker. */
const possible =
  window.isSecureContext && 'Notification' in window && !navigator.userAgent.includes('Android');

/** Notifications of the system. */
export class BrowserNotifications implements Notifications {
  readonly #listeners = new Set<() => void>();
  readonly #onClick: () => void;

  /** @param onClick What a click on a notification does; by default the page comes to the front.
   * A program with a window of its own may show that window instead. */
  constructor({ onClick = () => window.focus() }: { onClick?: () => void } = {}) {
    this.#onClick = onClick;
    if (possible) {
      // Also when the person decides in another page or in the settings of the browser.
      void navigator.permissions
        ?.query({ name: 'notifications' })
        .then((status) => status.addEventListener('change', this.#changed))
        .catch(() => undefined);
    }
  }

  get permission() {
    return possible ? Notification.permission : 'impossible';
  }

  onChange(listener: () => void) {
    this.#listeners.add(listener);
    return () => this.#listeners.delete(listener);
  }

  async ask() {
    if (possible) {
      await Notification.requestPermission();
      this.#changed();
    }
  }

  show({ call, name, type, silent }: ShownCall, signal: AbortSignal) {
    return new Promise<boolean>((resolve) => {
      // It stays until the call is answered or over.
      const notification = new Notification(`${name} is calling`, {
        body: type === 'video' ? 'Video call' : 'Audio call',
        tag: call,
        silent,
        requireInteraction: true,
      });
      notification.onshow = () => resolve(true);
      notification.onerror = () => resolve(false);
      notification.onclick = () => {
        this.#onClick();
        notification.close();
      };
      const close = () => {
        notification.close();
        resolve(false);
      };
      signal.addEventListener('abort', close, { once: true });
    });
  }

  readonly #changed = () => this.#listeners.forEach((listener) => listener());
}
