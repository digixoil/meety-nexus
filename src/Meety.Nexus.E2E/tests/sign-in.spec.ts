import { expect, test } from '@playwright/test';

// A browser signs in with a code from the operator, through the same address as the pages. There is
// no page for it yet, so the test sends the requests from a page of the application itself.
const nexusUrl = process.env.NEXUS_E2E_URL ?? '';
const code = process.env.NEXUS_E2E_CODE ?? '';

test('A browser signs in with a code and stays signed in', async ({ page, context }) => {
  expect(nexusUrl, 'NEXUS_E2E_URL').not.toBe('');
  expect(code, 'NEXUS_E2E_CODE').not.toBe('');
  const me = () => page.evaluate(async () => (await fetch('/api/v1/me')).status);

  await page.goto(nexusUrl);
  expect(await me()).toBe(401);
  const answer = await page.evaluate(async (oneTimeCode) => {
    const response = await fetch('/api/v1/devices', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ code: oneTimeCode, deviceName: 'Stack check' }),
    });
    return { status: response.status, body: (await response.json()) as object, readable: document.cookie };
  }, code);
  expect(answer.status).toBe(201);
  expect(answer.body).not.toHaveProperty('token');
  expect(answer.readable).not.toContain('nexus');

  // The sign-in is in a cookie, so it survives a reload and a new tab.
  await page.reload();
  expect(await me()).toBe(200);
  const second = await context.newPage();
  await second.goto(nexusUrl);
  expect(await second.evaluate(async () => (await fetch('/api/v1/me')).status)).toBe(200);
});
