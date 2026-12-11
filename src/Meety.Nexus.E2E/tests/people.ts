import { expect, type Browser, type BrowserContextOptions, type Page } from '@playwright/test';

export const nexusUrl = process.env.NEXUS_E2E_URL ?? '';

export type Watched = Window & {
  deviceRequests?: number;
  tones?: Set<AudioBufferSourceNode>;
  notifications?: Set<string>;
};

/** A person in a browser of their own. */
export async function signedIn(
  browser: Browser,
  code: string,
  options?: BrowserContextOptions,
  { url = nexusUrl, pretendSound = false } = {},
) {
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
    // A browser without a window has no system that could show them.
    const notifications = ((window as Watched).notifications = new Set());
    window.Notification = class extends EventTarget {
      static permission = 'granted';
      onshow?: () => void;
      constructor(readonly title: string) {
        super();
        notifications.add(title);
        setTimeout(() => this.onshow?.());
      }
      close() {
        notifications.delete(this.title);
      }
    } as unknown as typeof Notification;
  });
  if (pretendSound) {
    await context.addInitScript(() => {
      Object.defineProperty(AudioContext.prototype, 'state', { get: () => 'running' });
      AudioContext.prototype.resume = () => Promise.resolve();
    });
  }
  const page = await context.newPage();
  await page.goto(url);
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

/** How many tones can be heard from this page. */
export const tonesOf = (page: Page) =>
  page.evaluate(() => (window as Watched).tones?.size ?? 0).catch(() => 0);

const sum = async (nexus: Page, of: (page: Page) => Promise<number>) =>
  (await Promise.all(nexus.context().pages().map(of))).reduce((all, count) => all + count, 0);

/** How many tones can be heard from all pages of this person's browser. */
export const tones = (nexus: Page) => sum(nexus, tonesOf);

/** How many notifications all pages of this person's browser show. */
export const notifications = (nexus: Page) =>
  sum(nexus, (page) =>
    page.evaluate(() => (window as Watched).notifications?.size ?? 0).catch(() => 0),
  );
