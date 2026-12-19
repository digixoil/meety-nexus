import { describe, expect, it } from 'vitest';
import worker from '../../public/push-worker.js?raw';

type Shown = { title: string; options: { body?: string; tag?: string } };

/** Runs public/push-worker.js with a fake service worker scope and one push. */
async function push(answers: Record<string, unknown>, visible = false) {
  const shown: Shown[] = [];
  const badge: number[] = [];
  const closed: string[] = [];
  const listeners: Record<string, (event: { waitUntil(work: Promise<unknown>): void }) => void> =
    {};
  const self = {
    navigator: { setAppBadge: async (count: number) => void badge.push(count) },
    addEventListener: (name: string, listener: (typeof listeners)[string]) =>
      (listeners[name] = listener),
    clients: { matchAll: async () => (visible ? [{ visibilityState: 'visible' }] : []) },
    registration: {
      showNotification: async (title: string, options: Shown['options']) =>
        void shown.push({ title, options }),
      getNotifications: async () => [{ close: () => closed.push('nexus-call') }],
    },
  };
  const posted: string[] = [];
  const fetch = async (path: string, init?: { method?: string }) => {
    if (init?.method === 'POST') {
      posted.push(path);
    }
    return path in answers
      ? { ok: true, json: async () => answers[path] }
      : { ok: false, status: 503, json: async () => ({}) };
  };
  new Function('self', 'fetch', worker)(self, fetch);
  let work: Promise<unknown> = Promise.resolve();
  listeners.push?.({ waitUntil: (promise) => (work = promise) });
  await work;
  return { shown, closed, badge, posted };
}

const alice = { displayName: 'Alice Berg' };
const ringing = {
  current: { id: 'c1', role: 'recipient', state: 'connecting', type: 'video', otherUser: alice },
};

describe('push worker', () => {
  it('names the caller of a call that rings and reports that it is shown', async () => {
    const { shown, closed, posted } = await push({ '/api/v1/calls/current': ringing });
    expect(posted).toEqual(['/api/v1/calls/c1/notified']);
    expect(shown).toMatchObject([
      { title: 'Alice Berg is calling', options: { body: 'Video call', tag: 'nexus-call' } },
    ]);
    expect(closed).toEqual([]);
  });

  it('names the caller of a missed call and closes the ringing one', async () => {
    const { shown, closed, badge } = await push({
      '/api/v1/calls/current': { current: null },
      '/api/v1/calls?missed=true': {
        calls: [{ new: true, type: 'audio', otherUser: alice }],
        newMissed: 2,
      },
    });
    expect(shown).toMatchObject([
      { title: 'Missed call from Alice Berg', options: { body: 'Audio call' } },
    ]);
    expect(closed).toEqual(['nexus-call']);
    expect(badge).toEqual([2]);
  });

  it('stays neutral without an answer and silent beside a visible page', async () => {
    expect((await push({})).shown).toMatchObject([
      { title: 'Nexus', options: { body: 'Open Nexus to see your calls.' } },
    ]);
    expect((await push({ '/api/v1/calls/current': ringing }, true)).shown).toEqual([]);
  });
});
