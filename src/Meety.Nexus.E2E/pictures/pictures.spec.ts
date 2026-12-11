import { expect, test, type Browser, type Page } from '@playwright/test';
import { randomUUID } from 'node:crypto';

// Takes the pictures of the documentation from a new installation. ci/image-check.sh starts one.
const url = process.env.NEXUS_E2E_URL ?? '';
const [alice = '', bob = '', carla = '', david = ''] = (
  process.env.NEXUS_E2E_PICTURE_CODES ?? ''
).split(' ');
const adminLink = process.env.NEXUS_E2E_ADMIN_LINK ?? '';
const folder = process.env.NEXUS_E2E_PICTURES ?? '';

const take = async (page: Page, name: string) => {
  await page.evaluate(() => document.fonts.ready);
  await page.screenshot({ path: `${folder}/${name}.png`, fullPage: true, animations: 'disabled' });
};
const press = (page: Page, name: string | RegExp) =>
  page.getByRole('button', { name, exact: true }).click();

async function open(browser: Browser, size: { width: number; height: number }, scale = 2) {
  const context = await browser.newContext({
    viewport: size,
    deviceScaleFactor: scale,
    locale: 'en-GB',
    colorScheme: 'light',
    permissions: ['camera', 'microphone', 'notifications'],
  });
  // This browser has no notifications, whatever it is allowed. The pictures show the usual case.
  await context.addInitScript(() =>
    Object.defineProperty(Notification, 'permission', { get: () => 'granted' }),
  );
  return context.newPage();
}

async function signIn(page: Page, code: string, device: string) {
  await page.goto(url);
  await page.getByLabel('Code').fill(code);
  await page.getByLabel('Name of this device').fill(device);
  await press(page, 'Sign in');
  await expect(page.getByText('Connected', { exact: true })).toBeVisible();
}

/** Somebody who uses a program instead of a browser. */
async function program(code: string) {
  const answer = await fetch(`${url}/api/v1/devices`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ code, deviceName: 'Terminal' }),
  });
  const { token, user } = (await answer.json()) as { token: string; user: { id: string } };
  const send = async (method: string, path: string, body?: object) => {
    const sent = await fetch(`${url}/api/v1/${path}`, {
      method,
      headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
      body: body && JSON.stringify(body),
    });
    return (await sent.json()) as { call: { id: string } | null };
  };
  return {
    id: user.id,
    call: async (userId: string, type: string) =>
      (await send('POST', 'calls', { requestId: randomUUID(), userId, type })).call?.id ?? '',
    act: (call: string, action: string) => send('POST', `calls/${call}/${action}`),
  };
}

test('Pictures', async ({ browser }) => {
  test.setTimeout(240_000);
  expect(folder, 'NEXUS_E2E_PICTURES').not.toBe('');

  const computer = await open(browser, { width: 560, height: 420 });
  await computer.goto(url);
  await computer.getByLabel('Code').fill('K7RM-2XWD-9PTA');
  await computer.getByLabel('Name of this device').fill('Laptop');
  await take(computer, 'sign-in');

  const phone = await open(browser, { width: 390, height: 700 });
  await signIn(computer, alice, 'Laptop');
  await signIn(phone, bob, 'Phone');
  const people = [await program(carla), await program(david)] as const;

  // Some people to find again, and calls that are over.
  const find = computer.getByLabel('Find people');
  for (const name of ['Bob', 'Carla', 'David']) {
    await find.fill(name);
    await computer.getByRole('button', { name: new RegExp(`^${name}.* in my list`) }).click();
  }
  await find.fill('');
  const self = await computer.evaluate(async () => {
    const answer = await fetch('/api/v1/me');
    return ((await answer.json()) as { user: { id: string } }).user.id;
  });
  await people[0].call(self, 'video');
  await press(computer, 'Decline');
  await press(computer, 'Close');
  const call = await people[1].call(self, 'audio');
  await expect(computer.getByRole('heading', { name: 'David Kim' })).toBeVisible();
  await people[1].act(call, 'cancel');
  await press(computer, 'Close');
  await computer.waitForTimeout(500);
  await take(computer, 'start');

  // Bob is called, and answers.
  await find.fill('Bob');
  await computer.getByRole('button', { name: /^Video call to Bob/ }).first().click();
  await expect(computer.getByText('Ringing…')).toBeVisible();
  await take(computer, 'calling');
  await take(phone, 'incoming-phone');
  await press(phone, 'Accept');
  await expect(computer.getByRole('link', { name: 'Open meeting' })).toBeVisible();
  await take(computer, 'ready');

  // Nexus Admin, while the call goes on.
  const admin = await open(browser, { width: 1000, height: 640 }, 1.5);
  await admin.goto(adminLink);
  await admin.getByLabel('Password', { exact: true }).fill('only for the pictures');
  await admin.getByLabel('Password again').fill('only for the pictures');
  await take(admin, 'admin-setup');
  await press(admin, 'Save and sign in');
  await expect(admin.getByRole('cell', { name: 'Alice Berg' })).toBeVisible();
  await take(admin, 'admin-overview');
  const pages = admin.getByRole('navigation');
  await pages.getByRole('link', { name: 'Users' }).click();
  await expect(admin.getByText('Emma Novak')).toBeVisible();
  await take(admin, 'admin-users');
  await admin.getByRole('link', { name: 'emma', exact: true }).click();
  await press(admin, 'Create code');
  await expect(admin.getByText(/^\w{4}-\w{4}-\w{4}$/)).toBeVisible();
  await take(admin, 'admin-code');
  await admin.goBack();
  await admin.getByRole('link', { name: 'alice', exact: true }).click();
  await expect(admin.getByRole('cell', { name: 'Connected', exact: true })).toBeVisible();
  await take(admin, 'admin-user');
  await pages.getByRole('link', { name: 'Audit records' }).click();
  await expect(admin.getByRole('cell', { name: 'Create code' }).first()).toBeVisible();
  await take(admin, 'admin-audit');
  await pages.getByRole('link', { name: 'Recovery' }).click();
  await expect(admin.getByText(/Nothing is left|From before/)).toBeVisible();
  await take(admin, 'admin-recovery');

  await press(computer, 'Hang up');
  await press(computer, 'Close');
  const devices = computer.getByRole('region', { name: 'My devices' });
  await devices.getByRole('button', { name: 'Show' }).click();
  await devices.getByRole('button', { name: 'Add a device' }).click();
  await expect(devices.getByRole('img', { name: 'QR code of the link' })).toBeVisible();
  await devices.screenshot({ path: `${folder}/add-device.png` });
});
