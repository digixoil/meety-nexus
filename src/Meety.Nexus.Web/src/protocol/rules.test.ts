import { Api } from './api';
import { CallOnScreen } from './callOnScreen';
import { EventText } from './eventText';
import type { Call, CallState } from './types';
import { waitAfter } from './waits';

const call = (id: string, state: CallState, version: number): Call => ({
  id,
  state,
  version,
  type: 'audio',
  role: 'caller',
  otherUser: { id: 'u', displayName: 'Bob' },
  onThisDevice: true,
  failure: null,
  endsAt: null,
});

describe('waits', () => {
  test('grow to ten seconds, each varied a little', () => {
    const middle = [1, 2, 3, 4, 5, 6, 60].map((failures) => waitAfter(failures, () => 0.5));
    expect(middle).toEqual([1000, 2000, 4000, 8000, 10000, 10000, 10000]);
    expect([waitAfter(0, () => 0), waitAfter(0, () => 1)]).toEqual([0, 1000]);
    expect([waitAfter(3, () => 0), waitAfter(3, () => 1)].map(Math.round)).toEqual([3200, 4800]);
  });
});

test('joining gives the link, or what is true now', async () => {
  const requests: unknown[] = [];
  const answer = (status: number, body: unknown) =>
    new Api({
      fetch: (url, init) => {
        requests.push([init?.method, url, init?.body]);
        return Promise.resolve(Response.json(body, { status }));
      },
    });
  await expect(answer(200, { url: 'https://meet.test/a' }).join('1')).resolves.toBe(
    'https://meet.test/a',
  );
  const now = { type: 'urn:x', revision: 7, current: null, call: { ...call('1', 'ended', 5) } };
  await expect(answer(409, now).join('1')).resolves.toMatchObject({
    refused: 'urn:x',
    revision: 7,
    current: null,
    call: { state: 'ended' },
  });
  await expect(answer(404, { type: 'urn:y' }).join('1')).rejects.toMatchObject({ status: 404 });
  expect(requests[0]).toEqual(['POST', '/api/v1/calls/1/join', null]);
});

describe('event text', () => {
  const bytes = new TextEncoder().encode(
    ': comment\nevent: sync\ndata: {}\n\nevent: call\r\ndata: {"a":\r\ndata: "ö"}\r\n\r\n',
  );

  test.each([1, 2, 3, 7, 1000])('is read in pieces of %i bytes', (size) => {
    const text = new EventText();
    const events = [];
    for (let at = 0; at < bytes.length; at += size) {
      events.push(...text.add(bytes.slice(at, at + size)));
    }
    expect(events).toEqual([
      { name: 'sync', data: '{}' },
      { name: 'call', data: '{"a":\n"ö"}' },
    ]);
  });
});

describe('call on the screen', () => {
  test('a late answer about an ended call does not remove the next one', () => {
    const screen = new CallOnScreen();
    screen.situation({ revision: 42, settingsVersion: 0, current: call('a', 'ringing', 2) });
    screen.situation({ revision: 44, settingsVersion: 0, current: call('b', 'connecting', 1) });
    screen.action({
      revision: 43,
      settingsVersion: 0,
      current: null,
      call: call('a', 'cancelled', 3),
      refused: null,
    });
    expect(screen.call?.id).toBe('b');
    expect(screen.unclear).toBeNull();
  });

  test('the result of the own action shows the end at once', () => {
    const screen = new CallOnScreen();
    screen.situation({ revision: 1, settingsVersion: 0, current: call('a', 'ready', 4) });
    screen.action({
      revision: 2,
      settingsVersion: 0,
      current: null,
      call: call('a', 'ended', 5),
      refused: null,
    });
    expect(screen.call?.state).toBe('ended');
    expect(screen.unclear).toBeNull();
    screen.dismiss('a');
    expect(screen.call).toBeNull();
  });

  test('a call that disappeared stays until somebody says how it ended', () => {
    const screen = new CallOnScreen();
    screen.situation({ revision: 1, settingsVersion: 0, current: call('a', 'ringing', 2) });
    screen.situation({ revision: 2, settingsVersion: 0, current: null });
    expect(screen.call?.state).toBe('ringing');
    expect(screen.unclear).toBe('a');
    screen.one(call('b', 'ended', 9)); // another call
    screen.one(call('a', 'connecting', 1)); // older
    expect(screen.call?.state).toBe('ringing');
    expect(screen.unclear).toBe('a');
    screen.one(call('a', 'missed', 3));
    expect(screen.call?.state).toBe('missed');
    expect(screen.unclear).toBeNull();
  });

  test('one call by its ID never becomes the current one', () => {
    const screen = new CallOnScreen();
    screen.one(call('a', 'ringing', 2));
    expect(screen.call).toBeNull();
  });

  test('after sync also a lower revision counts', () => {
    const screen = new CallOnScreen();
    screen.situation({ revision: 50, settingsVersion: 0, current: call('a', 'ringing', 2) });
    screen.situation({ revision: 7, settingsVersion: 0, current: null });
    expect(screen.unclear).toBeNull();
    screen.forgetRevision();
    screen.situation({ revision: 7, settingsVersion: 0, current: null });
    expect(screen.unclear).toBe('a');
  });

  test('a start that is over at once is shown, but not over a current call', () => {
    const screen = new CallOnScreen();
    screen.started({
      revision: 1,
      settingsVersion: 0,
      current: null,
      call: call('a', 'busy', 1),
      refused: null,
    });
    expect(screen.call?.state).toBe('busy');
    const incoming = call('b', 'ringing', 2);
    screen.situation({ revision: 3, settingsVersion: 0, current: incoming });
    screen.started({
      revision: 2,
      settingsVersion: 0,
      current: null,
      call: call('c', 'busy', 1),
      refused: null,
    });
    expect(screen.call).toBe(incoming);
    screen.dismiss('b'); // the current call cannot be dismissed
    expect(screen.call).toBe(incoming);
  });
});
