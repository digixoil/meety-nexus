import { expect, test, type Browser, type Page } from '@playwright/test';

// The whole path: two people sign in, one finds and calls the other, and both hear and see each
// other in the meeting.
const nexusUrl = process.env.NEXUS_E2E_URL ?? '';
const meetyUrl = process.env.NEXUS_E2E_MEETY_PUBLIC_URL ?? '';
const codes = (process.env.NEXUS_E2E_CALL_CODES ?? '').split(' ');
const callerName = 'stack-check-caller';
const recipientName = 'stack-check-recipient';

type Watched = Window & { deviceRequests?: number };

async function signedIn(browser: Browser, code: string) {
  const context = await browser.newContext();
  await context.addInitScript(() => {
    const { mediaDevices } = navigator;
    const original = mediaDevices.getUserMedia.bind(mediaDevices);
    mediaDevices.getUserMedia = (wanted) => {
      const watched = window as Watched;
      watched.deviceRequests = (watched.deviceRequests ?? 0) + 1;
      return original(wanted);
    };
  });
  const page = await context.newPage();
  await page.goto(nexusUrl);
  await page.getByLabel('Code').fill(code);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByText('Connected', { exact: true })).toBeVisible();
  return page;
}

const card = (page: Page) => page.getByRole('region', { name: 'Video call' });
const press = (page: Page, name: string) => page.getByRole('button', { name }).click();

/** Opens the meeting from Nexus and goes in, with both devices switched on by hand. */
async function join(nexus: Page, name: string) {
  const opened = nexus.context().waitForEvent('page');
  await card(nexus).getByRole('link', { name: 'Open meeting' }).click();
  const meeting = await opened;
  await meeting.getByLabel('Your name').fill(name);
  await meeting.getByRole('button', { name: 'Continue' }).click();
  expect(new URL(meeting.url()).origin).toBe(new URL(meetyUrl).origin);
  expect(await meeting.evaluate(() => window.opener as unknown)).toBeNull();

  // Although it is a video call, nothing is on before the person says so.
  for (const device of ['Microphone', 'Camera']) {
    const own = meeting.getByRole('switch', { name: device });
    await expect(own).toHaveAttribute('aria-checked', 'false');
    await own.click();
    await expect(own).toHaveAttribute('aria-checked', 'true');
  }
  await meeting.getByRole('button', { name: 'Join meeting' }).click();
  return meeting;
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

/** How many pictures (own and foreign) move. */
const moving = (page: Page): Promise<number> =>
  page.evaluate(async () => {
    const videos = [...document.querySelectorAll('video')];
    const frames = () => videos.map((video) => video.getVideoPlaybackQuality().totalVideoFrames);
    const before = frames();
    await new Promise((resolve) => setTimeout(resolve, 1_000));
    return frames().filter((count, index) => count > (before[index] ?? 0)).length;
  });

test('Two people call, meet, hear and see each other', async ({ browser }) => {
  test.setTimeout(120_000);
  expect(codes, 'NEXUS_E2E_CALL_CODES').toHaveLength(2);
  expect(meetyUrl, 'NEXUS_E2E_MEETY_PUBLIC_URL').not.toBe('');
  const caller = await signedIn(browser, codes[0] ?? '');
  const recipient = await signedIn(browser, codes[1] ?? '');

  // Longer than a client waits in silence: the heartbeats arrive through the development server.
  await caller.waitForTimeout(13_000);
  await expect(caller.getByText('Connected', { exact: true })).toBeVisible();

  // The caller sees the difference between "not reached yet" and "it rings".
  let report = () => undefined as void;
  const held = new Promise<void>((resolve) => (report = resolve));
  await recipient.route('**/ringing', async (route) => {
    await held;
    await route.continue();
  });
  await caller.getByLabel('Find people').fill('check-recip');
  await press(caller, `Video call to ${recipientName}`);
  await expect(card(recipient).getByRole('heading')).toHaveText(callerName);
  await expect(recipient).toHaveTitle(`${callerName} is calling`);
  await caller.waitForTimeout(1_000);
  await expect(card(caller).getByRole('status')).toHaveText('Connecting…');
  report();
  await expect(card(caller).getByRole('status')).toHaveText('Ringing…');

  await press(recipient, 'Accept');
  const meetings = [await join(caller, 'Alice'), await join(recipient, 'Bob')] as const;
  expect(meetings[0].url().split('?')[0]).toBe(meetings[1].url().split('?')[0]);
  for (const meeting of meetings) {
    await expect.poll(() => heard(meeting), { timeout: 20_000 }).toBeGreaterThan(0.01);
    await expect.poll(() => moving(meeting), { timeout: 20_000 }).toBeGreaterThanOrEqual(2);
  }

  // The measurement tells sound from silence. Pressed by keyboard, because the controls hide from a
  // mouse that is not near them.
  await meetings[0].getByRole('button', { name: 'Microphone: on' }).press('Enter');
  await expect.poll(() => heard(meetings[1]), { timeout: 20_000 }).toBeLessThan(0.001);

  // Hanging up ends the call, but not the meeting.
  await press(caller, 'Hang up');
  await expect(card(recipient).getByRole('status')).toHaveText('Call ended');
  expect(await heard(meetings[0])).toBeGreaterThan(0.01);

  for (const nexus of [caller, recipient]) {
    expect(await nexus.evaluate(() => (window as Watched).deviceRequests ?? 0)).toBe(0);
  }
});
