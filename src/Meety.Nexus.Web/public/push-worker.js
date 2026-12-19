// Shows that a call may be waiting while no page of Nexus is open. The wake carries nothing: the page
// asks the server what has happened. Keep this file small; it is no part of the bundle.

self.addEventListener('push', (event) => {
  event.waitUntil(
    self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then((pages) => {
      if (pages.some((page) => page.visibilityState === 'visible')) {
        return undefined; // The page shows the call itself.
      }
      return self.registration.showNotification('Nexus', {
        body: 'Someone is calling you.',
        tag: 'nexus-call',
        renotify: true,
        requireInteraction: true,
        icon: '/branding/nexus-icon-192.png',
      });
    }),
  );
});

self.addEventListener('notificationclick', (event) => {
  event.notification.close();
  event.waitUntil(
    self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then((pages) => {
      const page = pages.find((one) => new URL(one.url).pathname === '/');
      return page ? page.focus() : self.clients.openWindow('/');
    }),
  );
});
