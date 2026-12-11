import { expect, test, type Browser, type Page } from '@playwright/test';

// The whole path: two people sign in, one finds and calls the other, and both hear and see each
// other in the meeting.
const nexusUrl = process.env.NEXUS_E2E_URL ?? '';
const meetyUrl = process.env.NEXUS_E2E_MEETY_PUBLIC_URL ?? '';
const codes = (process.env.NEXUS_E2E_CALL_CODES ?? '').split(' ');
const callerName = 'stack-check-caller';
const recipientName = 'stack-check-recipient';

type Watched = Window & { deviceRequests?: number; tones?: Set<AudioBufferSourceNode> };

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
    const tones = ((window as Watched).tones = new Set());
    const { start, stop } = AudioBufferSourceNode.prototype;
    AudioBufferSourceNode.prototype.start = function (...when) {
      tones.add(this);
      this.addEventListener('ended', () => tones.delete(this));
      start.apply(this, when);
    };
    AudioBufferSourceNode.prototype.stop = function (...when) {
      tones.delete(this);
      stop.apply(this, when);
    };
  });
  const page = await context.newPage();
  await page.goto(nexusUrl);
  await page.getByLabel('Code').fill(code);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByText('Connected', { exact: true })).toBeVisible();
  return page;
}

const card = (page: Page, type = 'Video') => page.getByRole('region', { name: `${type} call` });
const press = (page: Page, name: string) => page.getByRole('button', { name, exact: true }).click();
const history = (page: Page) => page.getByRole('region', { name: 'Calls', exact: true });

/** How many tones can be heard from all pages of this person's browser. */
async function tones(nexus: Page) {
  const ofPages = nexus
    .context()
    .pages()
    .map((page) => page.evaluate(() => (window as Watched).tones?.size ?? 0).catch(() => 0));
  return (await Promise.all(ofPages)).reduce((sum, count) => sum + count, 0);
}

/** Presses a button in Nexus that opens another page. */
async function opens(nexus: Page, name: string) {
  const opened = nexus.context().waitForEvent('page');
  await press(nexus, name);
  return opened;
}

/** The opened page becomes the meeting by itself. */
const becomesMeeting = (page: Page) =>
  page.waitForURL((url) => url.origin === new URL(meetyUrl).origin);

/** Meety asks only for a name, once per browser. */
async function inMeeting(meeting: Page, name: string) {
  await becomesMeeting(meeting);
  await meeting.getByLabel('Your name').fill(name);
  await meeting.getByRole('button', { name: 'Continue' }).click();
  expect(await meeting.evaluate(() => window.opener as unknown)).toBeNull();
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

test('Two people call each other and are connected at once', async ({ browser }) => {
  test.setTimeout(180_000);
  expect(codes, 'NEXUS_E2E_CALL_CODES').toHaveLength(2);
  expect(meetyUrl, 'NEXUS_E2E_MEETY_PUBLIC_URL').not.toBe('');
  const caller = await signedIn(browser, codes[0] ?? '');
  const recipient = await signedIn(browser, codes[1] ?? '');

  // A call that an interrupted run has left behind.
  const field = caller.getByLabel('Find people');
  const left = caller.getByRole('button', { name: /^(Hang up|Cancel)$/ });
  await expect(field.or(left)).toBeVisible();
  if (await left.isVisible()) {
    await left.click();
    await expect(field).toBeVisible();
  }

  // Longer than a client waits in silence: the heartbeats arrive through the development server.
  await caller.waitForTimeout(13_000);
  await expect(caller.getByText('Connected', { exact: true })).toBeVisible();

  // The caller sees the difference between "not reached yet" and "it rings".
  let report = () => undefined as void;
  const held = new Promise<void>((resolve) => (report = resolve));
  await recipient.context().route('**/ringing', async (route) => {
    await held;
    await route.continue();
  });
  // A second tab that may play as well.
  const tab = await recipient.context().newPage();
  await tab.goto(nexusUrl);
  await tab.getByRole('heading', { name: 'Meety Nexus' }).click();
  await expect(tab.getByText('Connected', { exact: true })).toBeVisible();

  await caller.getByLabel('Find people').fill('check-recip');
  const callerPage = await opens(caller, `Video call to ${recipientName}`);
  await expect(card(recipient).getByRole('heading')).toHaveText(callerName);
  await expect(recipient).toHaveTitle(`${callerName} is calling`);
  await caller.waitForTimeout(1_000);
  await expect(card(caller).getByRole('status')).toHaveText('Connecting…');
  expect(await tones(caller)).toBe(0);
  report();
  await expect(card(caller).getByRole('status')).toHaveText('Ringing…');
  await expect(card(callerPage).getByRole('status')).toHaveText('Ringing…');

  // Both hear it, from one tab each. The called person can mute it and still answer.
  for (const person of [caller, recipient]) {
    await expect.poll(() => tones(person)).toBe(1);
    await person.waitForTimeout(500);
    expect(await tones(person)).toBe(1);
  }
  await press(tab, 'Mute');
  await expect.poll(() => tones(recipient)).toBe(0);
  await expect(card(recipient).getByRole('button')).toHaveText(['Accept', 'Decline']);
  expect(await tones(caller)).toBe(1);
  await tab.close();

  const recipientPage = await opens(recipient, 'Accept');
  await expect.poll(() => tones(caller)).toBe(0);
  const meetings = [
    await inMeeting(callerPage, 'Alice'),
    await inMeeting(recipientPage, 'Bob'),
  ] as const;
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

  // The browsers are known to Meety now: an audio call connects without any question.
  await Promise.all(meetings.map((meeting) => meeting.close()));
  await press(caller, 'Close');
  await caller.getByLabel('Find people').fill('check-recip');
  const callerTalk = await opens(caller, `Audio call to ${recipientName}`);
  await expect(card(recipient, 'Audio').getByRole('status')).toHaveText('Incoming call');
  const recipientTalk = await opens(recipient, 'Accept');
  for (const talk of [callerTalk, recipientTalk]) {
    await becomesMeeting(talk);
    await expect.poll(() => heard(talk), { timeout: 20_000 }).toBeGreaterThan(0.01);
    await expect(talk.getByRole('button', { name: 'Camera: off' })).toBeAttached();
    expect(await moving(talk)).toBe(0);
  }
  await press(recipient, 'Hang up');
  await expect(card(caller, 'Audio').getByRole('status')).toHaveText('Call ended');

  // Without a meeting the caller's second page closes by itself.
  const inVain = await opens(caller, 'Call again');
  const closed = inVain.waitForEvent('close');
  await press(recipient, 'Decline');
  await closed;
  await expect(card(caller, 'Audio').getByRole('status')).toHaveText('Declined');
  await expect(history(recipient)).toContainText('You declined');

  // A missed call is in the history at once, and one click there calls back. Without the sound the
  // called person only sees it.
  const sound = recipient.getByRole('checkbox', { name: 'Sound for incoming calls' });
  const saved = () => recipient.waitForResponse((answer) => answer.url().endsWith('/settings'));
  const off = saved();
  await sound.uncheck();
  expect((await off).status()).toBe(200);
  await opens(caller, 'Call again');
  await expect(card(recipient, 'Audio').getByRole('status')).toHaveText('Incoming call');
  await expect.poll(() => tones(caller)).toBe(1);
  expect(await tones(recipient)).toBe(0);
  await press(caller, 'Cancel');
  // Not simply the first one: clocks of development machines jump, so calls of the same second can
  // change places.
  const missed = history(recipient).getByRole('listitem').filter({ hasText: 'New' });
  await expect(missed).toContainText(/^stack-check-caller New\s*Missed · Audio/);
  await history(recipient).getByRole('button', { name: 'Missed' }).click();
  await expect(missed).toContainText('Missed · Audio');
  const back = recipient.context().waitForEvent('page');
  await missed.getByRole('button', { name: /^Call back/ }).click();
  await back;
  await expect(card(caller, 'Audio').getByRole('heading')).toHaveText(recipientName);
  await press(caller, 'Decline');

  await expect(sound).not.toBeChecked();
  const on = saved();
  await sound.check();
  expect((await on).status()).toBe(200);

  // Everybody clears only the own history.
  await press(recipient, 'Clear history');
  await press(recipient, 'Clear');
  await expect(history(recipient)).toContainText('No missed calls');
  await history(recipient).getByRole('button', { name: 'All' }).click();
  await expect(history(recipient)).toContainText('No calls yet');
  await expect(history(caller)).toContainText('You declined');

  for (const nexus of [caller, recipient]) {
    expect(await nexus.evaluate(() => (window as Watched).deviceRequests ?? 0)).toBe(0);
  }
});
