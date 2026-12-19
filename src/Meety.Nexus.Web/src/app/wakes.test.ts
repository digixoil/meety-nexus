import { WakeApi } from '../protocol';
import type { Push } from './platform';
import { Wakes, type WakeState } from './wakes';

const path = '/api/v1/devices/current/notifications';
const key = 'BKey';
const subscription = (name: string) => ({
  endpoint: `https://fcm.googleapis.com/fcm/send/${name}`,
});

let requests: string[];
let answers: Record<string, () => Response | Promise<Response>>;
let states: WakeState[];
let push: Push & {
  subscription: { subscription: unknown; key: string | null } | null;
  refuse: boolean;
  blocked: boolean;
};

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const offered = (registered: boolean) =>
  json({ providers: [{ id: 'web-push', options: { applicationServerKey: key }, registered }] });

const fetcher: typeof fetch = (input, init) => {
  const request = `${init?.method ?? 'GET'} ${String(input).replace(path, '')}${init?.body ? ` ${String(init.body)}` : ''}`;
  requests.push(request);
  const answer = answers[`${init?.method ?? 'GET'} ${String(input).replace(path, '')}`];
  return Promise.resolve(answer ? answer() : new Response(null, { status: 204 }));
};

const wakes = (withPush = true) =>
  new Wakes(new WakeApi(fetcher), withPush ? push : undefined, (state) => states.push(state));
const signal = () => new AbortController().signal;

beforeEach(() => {
  requests = [];
  states = [];
  answers = { 'GET ': () => offered(false) };
  let made = 0;
  push = {
    subscription: null,
    refuse: false,
    blocked: false,
    get state() {
      return this.blocked ? 'blocked' : 'possible';
    },
    current() {
      return Promise.resolve(this.subscription);
    },
    subscribe(withKey) {
      if (this.refuse) {
        this.blocked = true;
        return Promise.reject(new DOMException('Refused', 'NotAllowedError'));
      }
      this.subscription = { subscription: subscription(`new-${++made}`), key: withKey };
      return Promise.resolve(this.subscription.subscription);
    },
    unsubscribe() {
      requests.push('unsubscribe');
      this.subscription = null;
      return Promise.resolve();
    },
    settle(call) {
      requests.push(`settle ${call}`);
      return Promise.resolve();
    },
  };
});

test('is impossible without push in the platform or the provider on the server, and asks nothing without push', async () => {
  await wakes(false).follow(signal());
  expect([requests, states]).toEqual([[], ['impossible']]);

  answers['GET '] = () => json({ providers: [] });
  await wakes().follow(signal());
  answers['GET '] = () => new Response(null, { status: 404 }); // Servers before 0.4.6.
  await wakes().follow(signal());
  expect(states).toEqual(['impossible', 'impossible', 'impossible']);
});

test('names what the browser needs first', async () => {
  push.blocked = true;
  await wakes().follow(signal());
  expect(states).toEqual(['blocked']);
});

test('registers what the browser has whenever it starts, and forgets what the browser has lost', async () => {
  push.subscription = { subscription: subscription('old'), key };
  answers['GET '] = () => offered(true);
  await wakes().follow(signal());
  expect(requests).toEqual([
    'GET ',
    `PUT /web-push {"registration":${JSON.stringify(subscription('old'))}}`,
  ]);
  expect(states).toEqual(['on']);

  requests = [];
  push.subscription = null;
  await wakes().follow(signal());
  expect(requests).toEqual(['GET ', 'DELETE /web-push']);
  expect(states.at(-1)).toBe('off');
});

test('a subscription left over from another sign-in does not turn the switch on', async () => {
  // For example: signed out elsewhere while the page was closed, or unsubscribing failed.
  push.subscription = { subscription: subscription('old'), key };
  await wakes().follow(signal());
  expect([requests, states]).toEqual([['GET '], ['off']]);
});

test('a later decision wins over one that is still on its way', async () => {
  const one = wakes();
  await one.follow(signal());
  let answer: () => void = () => undefined;
  answers['PUT /web-push'] = () =>
    new Promise((resolve) => (answer = () => resolve(new Response(null, { status: 204 }))));
  const on = one.turnOn();
  const off = one.turnOff(); // While the registration is still on its way.
  await new Promise((resolve) => setTimeout(resolve));
  expect(requests.at(-1)).toMatch(/^PUT/);
  answer();
  await Promise.all([on, off]);
  expect(requests.slice(-2)).toEqual(['DELETE /web-push', 'unsubscribe']);
  expect(states.at(-1)).toBe('off');
});

test('subscribes again after the server has a new key, or when another user has the subscription', async () => {
  push.subscription = { subscription: subscription('old'), key: 'BOld' };
  answers['GET '] = () => offered(true);
  await wakes().follow(signal());
  expect(requests).toEqual([
    'GET ',
    'unsubscribe',
    `PUT /web-push {"registration":${JSON.stringify(subscription('new-1'))}}`,
  ]);

  requests = [];
  let first = true;
  answers['PUT /web-push'] = () => {
    const taken = first;
    first = false;
    return taken
      ? json({ type: 'urn:meety-nexus:registration-taken' }, 409)
      : new Response(null, { status: 204 });
  };
  await wakes().follow(signal());
  expect(requests.slice(1)).toEqual([
    `PUT /web-push {"registration":${JSON.stringify(subscription('new-1'))}}`,
    'unsubscribe',
    `PUT /web-push {"registration":${JSON.stringify(subscription('new-2'))}}`,
  ]);
  expect(states.at(-1)).toBe('on');
});

test('turns on and off in a click, and a refusal shows as blocked', async () => {
  const one = wakes();
  await one.follow(signal());
  await one.turnOn();
  expect(requests.at(-1)).toBe(
    `PUT /web-push {"registration":${JSON.stringify(subscription('new-1'))}}`,
  );
  await one.turnOff();
  expect(requests.slice(-2)).toEqual(['DELETE /web-push', 'unsubscribe']);
  expect(states).toEqual(['off', 'on', 'off']);

  push.refuse = true;
  await one.turnOn();
  expect(states.at(-1)).toBe('blocked');
});

test('a failing server keeps the switch off and says why', async () => {
  const one = wakes();
  await one.follow(signal());
  answers['PUT /web-push'] = () => json({ type: 'urn:meety-nexus:invalid-registration' }, 400);
  await expect(one.turnOn()).rejects.toMatchObject({ status: 400 });
  expect(states.at(-1)).toBe('off');
});

test('signing out drops the subscription of this browser and what it shows of calls', async () => {
  wakes().forget();
  await new Promise((resolve) => setTimeout(resolve));
  expect([requests, states]).toEqual([['settle null', 'unsubscribe'], ['impossible']]);
});
