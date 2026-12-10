import { Api } from './api';
import { Session } from './session';
import type { CallData, CallState } from './types';

/** A server in memory: each opened stream and each request waits until the test answers it. */
class FakeServer {
  streams: { send: (text: string) => void; aborted: boolean }[] = [];
  requests: {
    path: string;
    signal: AbortSignal | null | undefined;
    answer: (status: number, body: unknown) => void;
  }[] = [];
  refuseStreams: (() => Response) | null = null;
  attempts: number[] = [];

  readonly fetch: typeof fetch = (input, init) => {
    const path = String(input).replace('/api/v1', '');
    if (path === '/events') {
      this.attempts.push(performance.now());
      if (this.refuseStreams) {
        return Promise.resolve(this.refuseStreams());
      }
      const stream: FakeServer['streams'][number] = { send: () => undefined, aborted: false };
      const body = new ReadableStream<Uint8Array>({
        start: (controller) => {
          stream.send = (text) => controller.enqueue(new TextEncoder().encode(text));
        },
      });
      init?.signal?.addEventListener('abort', () => (stream.aborted = true));
      this.streams.push(stream);
      return Promise.resolve(new Response(body));
    }
    return new Promise((resolve, reject) => {
      init?.signal?.addEventListener('abort', () =>
        reject(new DOMException('aborted', 'AbortError')),
      );
      this.requests.push({
        path,
        signal: init?.signal,
        answer: (status, body) => resolve(new Response(JSON.stringify(body), { status })),
      });
    });
  };

  async event(name: string, data: unknown = {}) {
    this.streams.at(-1)?.send(`event: ${name}\ndata: ${JSON.stringify(data)}\n\n`);
    await settle();
  }

  async answer(body: unknown, status = 200) {
    const request = this.requests.shift();
    if (!request) {
      throw new Error('Nobody has asked.');
    }
    request.answer(status, body);
    await settle();
    return request.path;
  }
}

const settle = () => vi.advanceTimersByTimeAsync(0);

const call = (
  id: string,
  state: CallState,
  version: number,
  secondsLeft: number | null = 20,
): CallData => ({
  id,
  state,
  version,
  secondsLeft,
  type: 'audio',
  role: 'recipient',
  otherUser: { id: 'u', displayName: 'Bob' },
  onThisDevice: false,
  failure: null,
});

let server: FakeServer;
let session: Session;

beforeEach(() => {
  vi.useFakeTimers();
  server = new FakeServer();
  session = new Session(new Api({ fetch: server.fetch }), () => 0.5);
});

afterEach(() => {
  session.stop();
  vi.useRealTimers();
});

const connect = async (revision = 1, current: CallData | null = null) => {
  session.start();
  await settle();
  await server.event('sync');
  await server.answer({ revision, current });
};

test('fetches after sync and after news, and counts the deadline from the moment of asking', async () => {
  session.start();
  await settle();
  expect(session.getSnapshot()).toEqual({ connection: 'connecting', upToDate: false, call: null });
  await server.event('sync');
  expect(session.getSnapshot()).toMatchObject({ connection: 'connected', upToDate: false });
  await server.answer({ revision: 1, current: null });
  expect(session.getSnapshot()).toEqual({ connection: 'connected', upToDate: true, call: null });

  const changes = vi.fn();
  session.subscribe(changes);
  await server.event('call', { revision: 2 });
  expect(session.getSnapshot().upToDate).toBe(false);
  const asked = performance.now();
  await vi.advanceTimersByTimeAsync(1500);
  expect(await server.answer({ revision: 2, current: call('a', 'connecting', 1, 18) })).toBe(
    '/calls/current',
  );
  expect(session.getSnapshot()).toMatchObject({
    upToDate: true,
    call: { id: 'a', endsAt: asked + 18_000 },
  });
  expect(changes).toHaveBeenCalled();

  await server.event('call', { revision: 2 }); // known already
  await server.event('heartbeat');
  expect(server.requests).toHaveLength(0);
});

test('asks once more if news arrive while it is asking, never twice at a time', async () => {
  await connect();
  for (const revision of [2, 3, 4]) {
    await server.event('call', { revision });
  }
  expect(server.requests).toHaveLength(1);
  await server.answer({ revision: 2, current: call('a', 'connecting', 1) });
  expect(session.getSnapshot()).toMatchObject({ upToDate: false, call: { version: 1 } });
  expect(server.requests).toHaveLength(1);
  await server.answer({ revision: 4, current: call('a', 'ringing', 2) });
  expect(session.getSnapshot()).toMatchObject({ upToDate: true, call: { state: 'ringing' } });
  expect(server.requests).toHaveLength(0);
});

test('a fetch that fails is repeated', async () => {
  await connect();
  await server.event('call', { revision: 2 });
  await server.answer({ type: 'x' }, 503);
  expect(server.requests).toHaveLength(0);
  expect(session.getSnapshot().upToDate).toBe(false);
  await vi.advanceTimersByTimeAsync(500);
  await server.answer({}, 500);
  await vi.advanceTimersByTimeAsync(1000);
  await server.answer({ revision: 2, current: call('a', 'ringing', 2) });
  expect(session.getSnapshot()).toMatchObject({ upToDate: true, call: { id: 'a' } });
});

test('asks how a call ended that has disappeared', async () => {
  await connect(1, call('a', 'ringing', 2));
  await server.event('call', { revision: 2 });
  await server.answer({ revision: 2, current: null });
  expect(await server.answer({ call: call('a', 'cancelled', 3, null) })).toBe('/calls/a');
  expect(session.getSnapshot()).toMatchObject({
    upToDate: true,
    call: { state: 'cancelled', endsAt: null },
  });
  session.dismiss('a');
  expect(session.getSnapshot().call).toBeNull();
});

test('a refused action says what is true, and does not throw', async () => {
  await connect(1, call('a', 'ringing', 2));
  const accepting = session.act('a', 'accept');
  await server.answer(
    { type: 'urn:x:call-moved-on', revision: 2, current: null, call: call('a', 'missed', 3, null) },
    409,
  );
  expect((await accepting).refused).toBe('urn:x:call-moved-on');
  expect(session.getSnapshot().call?.state).toBe('missed');
});

test('answers to requests from before a new stream do not change the screen', async () => {
  await connect(9, call('a', 'ringing', 2));
  const cancelling = session.act('a', 'cancel');
  await server.event('call', { revision: 10 });
  const [action, fetching] = server.requests.splice(0);
  await server.event('sync');
  expect(fetching?.signal?.aborted).toBe(true);
  action?.answer(200, { revision: 10, current: null, call: call('a', 'cancelled', 3, null) });
  expect((await cancelling).call?.state).toBe('cancelled');
  expect(session.getSnapshot().call?.state).toBe('ringing');
  await server.answer({ revision: 3, current: null }); // a restored server
  await server.answer({ call: call('a', 'failed', 4, null) });
  expect(session.getSnapshot()).toMatchObject({ upToDate: true, call: { state: 'failed' } });
});

test('a silent stream is replaced after 12 seconds, without the help of the browser', async () => {
  await connect();
  await vi.advanceTimersByTimeAsync(5000);
  await server.event('heartbeat');
  await vi.advanceTimersByTimeAsync(11_999);
  expect(session.getSnapshot().connection).toBe('connected');
  await vi.advanceTimersByTimeAsync(1);
  expect(session.getSnapshot()).toMatchObject({ connection: 'connecting', upToDate: false });
  expect(server.streams[0]?.aborted).toBe(true);
  await vi.advanceTimersByTimeAsync(500);
  expect(server.streams).toHaveLength(2);
});

test('waits longer after each failed attempt, and briefly again after a stream that worked', async () => {
  await connect();
  await server.event('heartbeat');
  server.refuseStreams = () => new Response('{}', { status: 502 });
  await vi.advanceTimersByTimeAsync(12_000);
  server.attempts = [performance.now()];
  await vi.advanceTimersByTimeAsync(60_000);
  const waits = server.attempts
    .slice(1)
    .map((at, index) => Math.round(at - (server.attempts[index] ?? 0)));
  expect(waits).toEqual([500, 1000, 2000, 4000, 8000, 10000, 10000, 10000, 10000]);

  // A stream without sync has failed too, after 5 seconds.
  server.refuseStreams = null;
  await vi.advanceTimersByTimeAsync(5500);
  const before = server.streams.length;
  expect(before).toBe(2);
  await vi.advanceTimersByTimeAsync(14_999);
  expect(server.streams).toHaveLength(before);
  await vi.advanceTimersByTimeAsync(1);
  expect(server.streams).toHaveLength(before + 1);

  await server.event('sync');
  await server.event('heartbeat');
  await vi.advanceTimersByTimeAsync(12_500);
  expect(server.streams).toHaveLength(before + 2);
});

test('a stream that breaks before its first heartbeat does not count as a success', async () => {
  await connect();
  await vi.advanceTimersByTimeAsync(12_500);
  expect(server.streams).toHaveLength(2);
  await server.event('sync');
  await vi.advanceTimersByTimeAsync(12_999);
  expect(server.streams).toHaveLength(2);
  await vi.advanceTimersByTimeAsync(1);
  expect(server.streams).toHaveLength(3);
});

test('check tries at once, but respects a waiting time of the server', async () => {
  server.refuseStreams = () => new Response('{}', { status: 502 });
  session.start();
  await vi.advanceTimersByTimeAsync(4000);
  const before = server.attempts.length;
  session.check();
  await settle();
  expect(server.attempts).toHaveLength(before + 1);

  server.refuseStreams = () =>
    new Response('{}', { status: 503, headers: { 'Retry-After': '30' } });
  session.check();
  await settle();
  const asked = server.attempts.length;
  session.check();
  await vi.advanceTimersByTimeAsync(29_999);
  expect(server.attempts).toHaveLength(asked);
  await vi.advanceTimersByTimeAsync(1);
  expect(server.attempts).toHaveLength(asked + 1);
});

test('check replaces a stream that is late, and leaves a good one alone', async () => {
  await connect();
  await vi.advanceTimersByTimeAsync(5000);
  session.check();
  await settle();
  expect(server.streams).toHaveLength(1);
  await vi.advanceTimersByTimeAsync(1500);
  session.check();
  await settle();
  expect(server.streams).toHaveLength(2);
});

test.each(['stream', 'fetch', 'action'])(
  'signed out by the answer to a %s: no further attempts',
  async (by) => {
    const refused = () => new Response('{"type":"urn:x:sign-in-required"}', { status: 401 });
    if (by === 'stream') {
      server.refuseStreams = refused;
      session.start();
      await settle();
    } else if (by === 'fetch') {
      session.start();
      await settle();
      await server.event('sync');
      await server.answer({}, 401);
    } else {
      await connect(1, call('a', 'ringing', 2));
      const action = expect(session.act('a', 'accept')).rejects.toMatchObject({ signedOut: true });
      await server.answer({}, 401);
      await action;
    }
    expect(session.getSnapshot().connection).toBe('signedOut');
    const attempts = server.attempts.length;
    await vi.advanceTimersByTimeAsync(60_000);
    expect(server.attempts).toHaveLength(attempts);
    expect(session.getSnapshot().connection).toBe('signedOut');
  },
);
