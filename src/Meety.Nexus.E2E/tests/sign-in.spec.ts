import { expect, test } from '@playwright/test';

// A browser signs in with a code from the operator and keeps the sign-in in a cookie.
const nexusUrl = process.env.NEXUS_E2E_URL ?? '';
const code = process.env.NEXUS_E2E_CODE ?? '';

test('A browser signs in with a code and stays signed in', async ({ page, context }) => {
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
});
