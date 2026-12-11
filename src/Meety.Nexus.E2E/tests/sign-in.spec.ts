import { expect, test } from '@playwright/test';

// A browser signs in with a code from the operator and keeps the sign-in in a cookie.
const nexusUrl = process.env.NEXUS_E2E_URL ?? '';
const code = process.env.NEXUS_E2E_CODE ?? '';

test('A browser signs in with a code and stays signed in until it signs out', async ({
  page,
  context,
  browser,
}) => {
  expect(nexusUrl, 'NEXUS_E2E_URL').not.toBe('');
  expect(code, 'NEXUS_E2E_CODE').not.toBe('');

  await page.goto(nexusUrl);
  await expect(page.getByLabel('Name of this device')).toHaveValue(/^Chrome on /);
  await page.getByLabel('Code').fill('AAAA-AAAA-AAAA');
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('alert')).toHaveText('This code is not valid. Ask for a new one.');
  await page.getByLabel('Code').fill(code);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByText('Connected', { exact: true })).toBeVisible();
  expect(await page.evaluate(() => document.cookie)).not.toContain('nexus');

  await page.reload();
  await expect(page.getByText('Connected', { exact: true })).toBeVisible();
  const second = await context.newPage();
  await second.goto(nexusUrl);
  await expect(second.getByText('Connected', { exact: true })).toBeVisible();

  // It lets in another browser with a link, and signs it out again.
  const devices = page.getByRole('region', { name: 'My devices' });
  await devices.getByRole('button', { name: 'Show' }).click();
  await devices.getByRole('button', { name: 'Add a device' }).click();
  await expect(devices.getByRole('img', { name: 'QR code of the link' })).toBeVisible();
  const newCode = (await devices.getByText(/^\w{4}-\w{4}-\w{4}$/).textContent()) ?? '';
  const friend = await (await browser.newContext()).newPage();
  await friend.goto(`${nexusUrl}/#code=${newCode}`);
  await expect(friend.getByLabel('Code')).toHaveValue(newCode);
  const name = `Second browser ${newCode.slice(0, 4)}`;
  await friend.getByLabel('Name of this device').fill(name);
  await friend.getByRole('button', { name: 'Sign in' }).click();
  await expect(friend.getByText('Connected', { exact: true })).toBeVisible();
  expect(new URL(friend.url()).hash).toBe('');
  await expect(devices.getByText(`${name} is signed in.`)).toBeVisible();
  await devices.getByRole('button', { name: `Remove ${name}` }).click();
  await devices.getByRole('button', { name: 'Remove', exact: true }).click();
  await expect(friend.getByRole('button', { name: 'Sign in' })).toBeVisible();

  // Signing out counts for all tabs of the browser.
  await devices.getByRole('button', { name: 'Sign out' }).click();
  await devices.getByRole('group').getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByRole('button', { name: 'Sign in' })).toBeVisible();
  await expect(second.getByRole('button', { name: 'Sign in' })).toBeVisible();
});
