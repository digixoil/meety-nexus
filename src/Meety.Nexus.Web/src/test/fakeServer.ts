import type { CallData, CallState } from '../protocol';

/** A server in memory: each opened stream and each request waits until the test answers it. */
export class FakeServer {
  streams: { send: (text: string) => void; aborted: boolean }[] = [];
  requests: {
    path: string;
    content: unknown;
    signal: AbortSignal | null | undefined;
    answer: (status: number, body: unknown) => void;
    fail: () => void;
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
        content: typeof init?.body === 'string' ? JSON.parse(init.body) : undefined,
        signal: init?.signal,
        answer: (status, body) => resolve(new Response(JSON.stringify(body), { status })),
        fail: () => reject(new TypeError('network')),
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

export const settle = () => vi.advanceTimersByTimeAsync(0);

export const call = (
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
