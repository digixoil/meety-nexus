import { expect, test } from '@playwright/test';
import { card, history, press, signedIn, tones } from './people';
import { network } from './network';

// Somebody loses the network without any notice, and gets it back.
const codes = (process.env.NEXUS_E2E_CONNECTION_CODES ?? '').split(' ');
const friendName = 'stack-check-friend';
const travellerName = 'stack-check-traveller';

test('A lost connection: shown, then the truth, and nothing rings for too long', async ({
  browser,
}) => {
  test.setTimeout(180_000);
  expect(codes, 'NEXUS_E2E_CONNECTION_CODES').toHaveLength(2);
  const train = await network();
  const friend = await signedIn(browser, codes[0] ?? '');
  const traveller = await signedIn(browser, codes[1] ?? '', {
    proxy: { server: train.address },
  });
  const connected = traveller.getByText('Connected', { exact: true });
  const lost = traveller.getByText('Not connected. You cannot be called.');
  // Longer than a page waits in silence, so this network passes everything on.
  await traveller.waitForTimeout(13_000);
  await expect(connected).toBeVisible();

  // Noticed by the silence alone. Back in time for a call that has begun meanwhile: it rings.
  train.goDown();
  await expect(lost).toBeVisible({ timeout: 14_000 });
  await friend.getByLabel('Find people').fill('check-travel');
  await press(friend, `Audio call to ${travellerName}`);
  await expect(card(friend, 'Audio').getByRole('status')).toHaveText('Connecting…');
  await traveller.waitForTimeout(3_000);
  await expect(card(friend, 'Audio').getByRole('status')).toHaveText('Connecting…');
  train.comeBack();
  await expect(card(friend, 'Audio').getByRole('status')).toHaveText('Ringing…');
  await expect(card(traveller, 'Audio').getByRole('heading')).toHaveText(friendName);
  await expect(connected).toBeVisible();
  await expect.poll(() => tones(traveller)).toBe(1);

  // The caller cancels at once. The other page cannot know that, and gives up when the time is over.
  train.goDown();
  await press(friend, 'Cancel');
  await expect(card(friend, 'Audio').getByRole('status')).toHaveText('Cancelled');
  await expect(lost).toBeVisible({ timeout: 14_000 });
  expect(await tones(traveller)).toBe(1);
  await expect.poll(() => tones(traveller), { timeout: 45_000 }).toBe(0);
  await expect(card(traveller, 'Audio').getByRole('status')).toHaveText('No connection');
  await expect(card(traveller, 'Audio').getByRole('button')).toHaveCount(0);
  await expect(traveller).toHaveTitle('Meety Nexus');
  train.comeBack();
  await expect(card(traveller, 'Audio').getByRole('status')).toHaveText('Cancelled', {
    timeout: 20_000,
  });
  await expect(connected).toBeVisible();
  await expect(history(traveller).getByRole('listitem').first()).toContainText('Missed · Audio');
  train.close();
});
