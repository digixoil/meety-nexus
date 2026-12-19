import type { Push } from '../app';

/** It runs on its own while no page is open. Its address is also its scope: the whole client. */
const worker = '/push-worker.js';

/** Web Push through the service worker. Missing without HTTPS and in browsers without it. */
export function browserPush(): Push | undefined {
  if (!window.isSecureContext || !('serviceWorker' in navigator) || !('PushManager' in window)) {
    // Safari on iPhone and iPad offers it only in a page opened from the Home Screen.
    return isAppleMobile(navigator) && window.isSecureContext ? homeScreenOnly : undefined;
  }
  return {
    get state() {
      return 'Notification' in window && Notification.permission === 'denied'
        ? 'blocked'
        : 'possible';
    },
    current: async () => {
      const registration = await navigator.serviceWorker.getRegistration(worker);
      const subscription = await registration?.pushManager.getSubscription();
      return subscription
        ? {
            subscription: subscription.toJSON(),
            key: keyOf(subscription.options.applicationServerKey),
          }
        : null;
    },
    subscribe: async (key) => {
      const registration = await navigator.serviceWorker.register(worker);
      await navigator.serviceWorker.ready;
      const subscription = await registration.pushManager.subscribe({
        userVisibleOnly: true,
        applicationServerKey: bytesOf(key),
      });
      return subscription.toJSON();
    },
    unsubscribe: async () => {
      const registration = await navigator.serviceWorker.getRegistration(worker);
      await (await registration?.pushManager.getSubscription())?.unsubscribe();
    },
  };
}

const homeScreenOnly: Push = {
  state: 'homeScreen',
  current: () => Promise.resolve(null),
  subscribe: () => Promise.reject(new Error('Add Nexus to the Home Screen first.')),
  unsubscribe: () => Promise.resolve(),
};

/** Also iPads that call themselves Macs. */
export const isAppleMobile = ({
  userAgent,
  maxTouchPoints,
}: Pick<Navigator, 'userAgent' | 'maxTouchPoints'>) =>
  /iPhone|iPad|iPod/.test(userAgent) || (/Macintosh/.test(userAgent) && maxTouchPoints > 1);

export function bytesOf(base64Url: string) {
  const text = atob(base64Url.replace(/-/g, '+').replace(/_/g, '/'));
  return Uint8Array.from(text, (character) => character.charCodeAt(0));
}

export function keyOf(key: ArrayBuffer | null) {
  return key
    ? btoa(String.fromCharCode(...new Uint8Array(key)))
        .replace(/\+/g, '-')
        .replace(/\//g, '_')
        .replace(/=+$/, '')
    : null;
}
