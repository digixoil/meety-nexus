// Shows a call or a missed call while no page of Nexus is open. The wake carries nothing: this worker asks
// Nexus itself, with the cookie of this browser, so names never pass through the push service. Keep this
// file small; it is no part of the bundle.

const ringing = ['connecting', 'notified', 'ringing'];
const kinds = { audio: 'Audio call', video: 'Video call' };

self.addEventListener('push', (event) => event.waitUntil(show()));

async function show() {
  const pages = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
  if (pages.some((page) => page.visibilityState === 'visible')) {
    return; // The page shows the call itself.
  }
  const [title, options, call] = await describe().catch(() => [
    'Nexus',
    { body: 'Open Nexus to see your calls.', tag: 'nexus-call' },
  ]);
  await self.registration.showNotification(title, {
    icon: '/branding/nexus-icon-192.png',
    ...options,
  });
  if (call) {
    // The caller sees "Notified…" until the app itself rings. Nothing to do if this fails.
    await fetch(`/api/v1/calls/${call}/notified`, {
      method: 'POST',
      credentials: 'same-origin',
    }).catch(() => undefined);
  } else if (options.tag !== 'nexus-call') {
    for (const old of await self.registration.getNotifications({ tag: 'nexus-call' })) {
      old.close(); // The call is over.
    }
  }
}

async function describe() {
  const { current } = await ask('/api/v1/calls/current');
  if (current && current.role === 'recipient' && ringing.includes(current.state)) {
    return [
      `${nameOf(current)} is calling`,
      {
        body: kinds[current.type] ?? 'Call',
        tag: 'nexus-call',
        renotify: true,
        requireInteraction: true,
      },
      current.id,
    ];
  }
  const { calls, newMissed } = await ask('/api/v1/calls?missed=true');
  const missed = calls.find((call) => call.new);
  if (missed) {
    await self.navigator.setAppBadge?.(newMissed).catch(() => undefined);
    return [
      `Missed call from ${nameOf(missed)}`,
      { body: kinds[missed.type] ?? 'Call', tag: 'nexus-missed', renotify: true },
    ];
  }
  // Answered elsewhere or seen meanwhile. Browsers want something shown for every wake.
  return ['Nexus', { body: 'No call is waiting.', tag: 'nexus-over' }];
}

async function ask(path) {
  const answer = await fetch(path, { cache: 'no-store', credentials: 'same-origin' });
  if (!answer.ok) {
    throw new Error(`${answer.status}`);
  }
  return answer.json();
}

const nameOf = (call) => call.otherUser?.displayName || 'Someone';

self.addEventListener('notificationclick', (event) => {
  event.notification.close();
  event.waitUntil(
    self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then((pages) => {
      const page = pages.find((one) => new URL(one.url).pathname === '/');
      return page ? page.focus() : self.clients.openWindow('/');
    }),
  );
});
