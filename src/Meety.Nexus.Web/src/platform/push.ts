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
      // Registered early, so that a click later can subscribe at once.
      const registration = await navigator.serviceWorker.register(worker);
      const subscription = await registration.pushManager.getSubscription();
      return subscription
        ? {
            subscription: subscription.toJSON(),
            key: keyOf(subscription.options.applicationServerKey),
          }
        : null;
    },
    subscribe: async (key) => {
      // First, while the click still counts: Safari asks only then.
      if (
        Notification.permission !== 'granted' &&
        (await Notification.requestPermission()) !== 'granted'
      ) {
        throw new DOMException('Notifications are not allowed.', 'NotAllowedError');
      }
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
    settle: (call) => closeShown((tag) => tag.startsWith(callTag) && tag !== callTag + call),
  };
}

/** As in push-worker.js. */
const callTag = 'nexus-call-';

/** Closes what the service worker shows with a tag that `which` names; also the notice that it could not
 * ask Nexus, since the page knows better now. */
export async function closeShown(which: (tag: string) => boolean) {
  const registration = await navigator.serviceWorker?.getRegistration(worker);
  for (const shown of (await registration?.getNotifications()) ?? []) {
    if (which(shown.tag) || shown.tag === 'nexus-check') {
      shown.close();
    }
  }
}

const homeScreenOnly: Push = {
  state: 'homeScreen',
  current: () => Promise.resolve(null),
  subscribe: () => Promise.reject(new Error('Add Nexus to the Home Screen first.')),
  unsubscribe: () => Promise.resolve(),
  settle: () => Promise.resolve(),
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
