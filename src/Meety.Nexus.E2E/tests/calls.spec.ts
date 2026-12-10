import { expect, test, type Browser, type Page } from '@playwright/test';

// Two browsers follow a call through the event stream. There are no views for it yet, so the pages
// load the protocol module from the development server and the test uses that.
const nexusUrl = process.env.NEXUS_E2E_URL ?? '';
const meetyUrl = process.env.NEXUS_E2E_MEETY_PUBLIC_URL ?? '';
const codes = (process.env.NEXUS_E2E_CALL_CODES ?? '').split(' ');

interface Shown {
  connection: string;
  upToDate: boolean;
  call: { id: string; state: string; otherUser: { displayName: string } } | null;
}
interface Session {
  start(): void;
  getSnapshot(): Shown;
  call(order: object): Promise<unknown>;
  act(id: string, action: string): Promise<unknown>;
}
interface Api {
  join(id: string): Promise<unknown>;
}
type SessionWindow = Window & { session: Session; api: Api };

async function signedIn(browser: Browser, code: string) {
  const page = await (await browser.newContext()).newPage();
  await page.goto(nexusUrl);
  const userId = await page.evaluate(async (oneTimeCode) => {
    const response = await fetch('/api/v1/devices', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ code: oneTimeCode, deviceName: 'Stack check' }),
    });
    const path = '/src/protocol/index.ts';
    const { Api, Session } = (await import(path)) as {
      Api: new () => Api;
      Session: new (api: Api) => Session;
    };
    const api = new Api();
    const session = new Session(api);
    session.start();
    Object.assign(window, { session, api });
    return ((await response.json()) as { user: { id: string } }).user.id;
  }, code);
  await expect.poll(async () => await shown(page)).toMatchObject({ connection: 'connected', upToDate: true });
  return { page, userId };
}

const shown = (page: Page) => page.evaluate(() => (window as unknown as SessionWindow).session.getSnapshot());
const state = async (page: Page) => (await shown(page)).call?.state;
const act = (page: Page, action: string) =>
  page.evaluate(async (wanted) => {
    const { session } = window as unknown as SessionWindow;
    await session.act(session.getSnapshot().call?.id ?? '', wanted);
  }, action);

const join = (page: Page) =>
  page.evaluate(async () => {
    const { session, api } = window as unknown as SessionWindow;
    return await api.join(session.getSnapshot().call?.id ?? '');
  });

test('Two browsers see every step of a call without asking for it, and get the same meeting', async ({ browser }) => {
  expect(codes, 'NEXUS_E2E_CALL_CODES').toHaveLength(2);
  const caller = await signedIn(browser, codes[0] ?? '');
  const recipient = await signedIn(browser, codes[1] ?? '');

  // Longer than a client waits in silence: the heartbeats arrive through the development server.
  await caller.page.waitForTimeout(13_000);
  expect((await shown(caller.page)).connection).toBe('connected');

  await caller.page.evaluate(
    (userId) =>
      (window as unknown as SessionWindow).session.call({ requestId: crypto.randomUUID(), userId, type: 'audio' }),
    recipient.userId,
  );
  await expect.poll(() => state(recipient.page)).toBe('connecting');
  await act(recipient.page, 'ringing');
  await expect.poll(() => state(caller.page)).toBe('ringing');
  await act(recipient.page, 'accept');
  await expect.poll(() => state(caller.page), { timeout: 20_000 }).toBe('ready');
  await expect.poll(() => state(recipient.page)).toBe('ready');
  const link = await join(caller.page);
  expect(new URL(link as string).origin).toBe(new URL(meetyUrl).origin);
  expect(await join(recipient.page)).toBe(link);
  await act(caller.page, 'hang-up');
  await expect.poll(() => state(recipient.page)).toBe('ended');
});
