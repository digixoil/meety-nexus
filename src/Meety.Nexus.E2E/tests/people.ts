import { expect, type Browser, type BrowserContextOptions, type Page } from '@playwright/test';

export const nexusUrl = process.env.NEXUS_E2E_URL ?? '';

export type Watched = Window & {
  deviceRequests?: number;
  tones?: Set<AudioBufferSourceNode>;
};

/** A person in a browser of their own. */
export async function signedIn(browser: Browser, code: string, options?: BrowserContextOptions) {
  const context = await browser.newContext(options);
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

export const card = (page: Page, type = 'Video') =>
  page.getByRole('region', { name: `${type} call` });
export const press = (page: Page, name: string) =>
  page.getByRole('button', { name, exact: true }).click();
export const history = (page: Page) => page.getByRole('region', { name: 'Calls', exact: true });

/** How many tones can be heard from all pages of this person's browser. */
export async function tones(nexus: Page) {
  const ofPages = nexus
    .context()
    .pages()
    .map((page) => page.evaluate(() => (window as Watched).tones?.size ?? 0).catch(() => 0));
  return (await Promise.all(ofPages)).reduce((sum, count) => sum + count, 0);
}
