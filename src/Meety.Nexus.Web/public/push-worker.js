// Shows a call or a missed call while no page of Nexus is open. The wake carries nothing: this worker asks
// Nexus itself, with the cookie of this browser, so names never pass through the push service. Keep this
// file small; it is no part of the bundle.
//
// Every wake shows something at once: browsers, Safari above all, withdraw the permission of a site whose
// wakes show nothing. Wakes are handled one after the other, so a late answer cannot overtake a newer one.

const ringing = ['connecting', 'notified', 'ringing'];
const kinds = { audio: 'Audio call', video: 'Video call' };
const callTag = 'nexus-call-'; // Followed by the id of the call.
const missedTag = 'nexus-missed';
const lookupTime = 4000;

let queue = Promise.resolve();

// A new version of this worker takes over at once: it serves no pages, so nothing can mix.
self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', (event) => event.waitUntil(self.clients.claim()));

self.addEventListener('push', (event) => {
  const work = queue.then(show, show);
  queue = work.catch(() => undefined);
  event.waitUntil(work);
});

async function show() {
  const pages = await self.clients.matchAll({ type: 'window', includeUncontrolled: true });
  // A visible page rings itself, but it may still be connecting: show the call quietly.
  const quiet = pages.some((page) => page.visibilityState === 'visible');
  const found = await describe(AbortSignal.timeout(lookupTime)).catch(() => null);
  if (!found) {
    await notify('Nexus', { body: 'Open Nexus to see your calls.', tag: 'nexus-check' }, quiet);
    return;
  }
  if (found.call && !found.missed) {
    await showCall(found.call, quiet);
    return;
  }
  await closeCalls(); // Over: answered somewhere, declined or missed.
  if (found.call) {
    await self.navigator.setAppBadge?.(found.count).catch(() => undefined);
    await notify(
      `Missed call from ${nameOf(found.call)}`,
      { body: kindOf(found.call), tag: missedTag },
      quiet,
    );
  } else {
    await notify('Nexus', { body: 'No call is waiting.', tag: 'nexus-check' }, true);
  }
}

/** What Nexus says now: a call that rings for this user, the newest missed one, or nothing. */
async function describe(signal) {
  const { current } = await ask('/api/v1/calls/current', signal);
  if (current && current.role === 'recipient' && ringing.includes(current.state)) {
    return { call: current };
  }
  const { calls, newMissed } = await ask('/api/v1/calls?missed=true', signal);
  const missed = calls.find((call) => call.new);
  return missed ? { call: missed, missed: true, count: newMissed } : {};
}

async function showCall(call, quiet) {
  const tag = callTag + call.id;
  const shown = (await self.registration.getNotifications({ tag })).length > 0;
  await closeCalls(tag);
  // A second wake for the same call replaces its notification without a second sound.
  await notify(`${nameOf(call)} is calling`, { body: kindOf(call), tag }, quiet || shown);
  if (shown) {
    return;
  }
  // The caller sees "Notified…" until the app itself rings. If the call has moved on meanwhile, the
  // answer says so, and the notification goes.
  const answer = await fetch(`/api/v1/calls/${call.id}/notified`, {
    method: 'POST',
    credentials: 'same-origin',
    signal: AbortSignal.timeout(lookupTime),
  }).catch(() => null);
  const state = answer && (await answer.json().catch(() => null))?.call?.state;
  if (answer && (!answer.ok || !ringing.includes(state))) {
    await closeCalls();
  }
}

function notify(title, options, quiet) {
  return self.registration.showNotification(title, {
    icon: '/branding/nexus-icon-192.png',
    timestamp: Date.now(),
    renotify: !quiet,
    silent: quiet,
    ...options,
  });
}

/** Closes the notifications of calls, except the one with `keep` as its tag. */
async function closeCalls(keep) {
  for (const old of await self.registration.getNotifications()) {
    if (old.tag?.startsWith(callTag) && old.tag !== keep) {
      old.close();
    }
  }
}

async function ask(path, signal) {
  const answer = await fetch(path, { cache: 'no-store', credentials: 'same-origin', signal });
  if (!answer.ok) {
    throw new Error(`${answer.status}`);
  }
  return answer.json();
}

const nameOf = (call) => call.otherUser?.displayName || 'Someone';
const kindOf = (call) => kinds[call.type] ?? 'Call';

self.addEventListener('notificationclick', (event) => {
  event.notification.close();
  event.waitUntil(
    self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then((pages) => {
      const page = pages.find((one) => new URL(one.url).pathname === '/');
      return page ? page.focus() : self.clients.openWindow('/');
    }),
  );
});
