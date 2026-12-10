import { expect, test, type Page } from '@playwright/test';

// The part of the way that Meety provides: a meeting made with the integration API carries sound
// between two browsers. Addresses and key as the Nexus server gets them.
const apiUrl = process.env.NEXUS_E2E_MEETY_API_URL ?? '';
const publicUrl = process.env.NEXUS_E2E_MEETY_PUBLIC_URL ?? '';
const apiKey = process.env.NEXUS_E2E_MEETY_API_KEY ?? '';

async function join(page: Page, url: string, name: string) {
  await page.goto(url);
  await page.getByLabel('Your name').fill(name);
  await page.getByRole('button', { name: 'Continue' }).click();

  // Nothing is switched on before the person says so.
  const microphone = page.getByRole('switch', { name: 'Microphone' });
  await expect(microphone).toHaveAttribute('aria-checked', 'false');
  await expect(page.getByRole('switch', { name: 'Camera' })).toHaveAttribute(
    'aria-checked',
    'false',
  );
  await microphone.click();
  await page.getByRole('button', { name: 'Join meeting' }).click();
}

/** The loudest sample that arrives from the other side within two seconds. The simulated
 * microphone beeps once per second; silence is 0. */
function heard(page: Page): Promise<number> {
  return page.evaluate(async () => {
    const streams = [...document.querySelectorAll('audio')]
      .map((element) => element.srcObject)
      .filter((source): source is MediaStream => source instanceof MediaStream);
    if (streams.length === 0) return 0;
    const context = new AudioContext();
    const analyser = context.createAnalyser();
    for (const stream of streams) context.createMediaStreamSource(stream).connect(analyser);
    const samples = new Float32Array(analyser.fftSize);
    let loudest = 0;
    const end = performance.now() + 2_000;
    while (performance.now() < end) {
      analyser.getFloatTimeDomainData(samples);
      for (const sample of samples) loudest = Math.max(loudest, Math.abs(sample));
      await new Promise((resolve) => setTimeout(resolve, 20));
    }
    await context.close();
    return loudest;
  });
}

test('A meeting from the integration API carries sound both ways', async ({ browser, request }) => {
  // Not skipped: without these the test would prove nothing.
  expect(apiUrl, 'NEXUS_E2E_MEETY_API_URL').not.toBe('');
  expect(apiKey, 'NEXUS_E2E_MEETY_API_KEY').not.toBe('');

  const created = await request.post(`${apiUrl}/integration/v1/meetings`, {
    headers: { Authorization: `Bearer ${apiKey}` },
  });
  expect(created.status()).toBe(201);
  const { url } = (await created.json()) as { url: string };
  expect(new URL(url).origin).toBe(new URL(publicUrl || apiUrl).origin);

  const alice = await (await browser.newContext()).newPage();
  const bob = await (await browser.newContext()).newPage();
  await join(alice, url, 'Alice');
  await join(bob, url, 'Bob');

  await expect(alice.getByText('Bob', { exact: true }).first()).toBeVisible();
  await expect(bob.getByText('Alice', { exact: true }).first()).toBeVisible();
  await expect.poll(() => heard(alice), { timeout: 20_000 }).toBeGreaterThan(0.01);
  await expect.poll(() => heard(bob), { timeout: 20_000 }).toBeGreaterThan(0.01);

  // The measurement tells sound from silence. Pressed by keyboard, because the
  // controls hide from a mouse that is not near them.
  await alice.getByRole('button', { name: 'Microphone: on' }).press('Enter');
  await expect.poll(() => heard(bob), { timeout: 20_000 }).toBeLessThan(0.001);
  expect(await heard(alice)).toBeGreaterThan(0.01);
});
