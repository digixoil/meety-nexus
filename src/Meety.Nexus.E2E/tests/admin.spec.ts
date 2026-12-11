import { expect, test, type Page } from '@playwright/test';
import { nexusUrl, press, signedIn } from './people';

// An administrator sets a password with the link from the command line, lets somebody in, sees the
// call of that person, and signs them out again.
const link = process.env.NEXUS_E2E_ADMIN_LINK ?? '';
const password = 'only for this check';

/** For a look at the pages afterwards. */
const picture = (page: Page, name: string) =>
  page.screenshot({ path: test.info().outputPath(`${name}.png`), fullPage: true });

test('An administrator manages a user', async ({ browser }) => {
  expect(link, 'NEXUS_E2E_ADMIN_LINK').not.toBe('');
  const context = await browser.newContext({ viewport: { width: 1024, height: 768 } });
  const admin = await context.newPage();
  await admin.goto(link);
  await admin.getByLabel('Password', { exact: true }).fill(password);
  await admin.getByLabel('Password again').fill(password);
  await press(admin, 'Save and sign in');
  await expect(admin.getByRole('heading', { name: 'Overview' })).toBeFocused();
  expect(new URL(admin.url()).hash).toBe('');
  expect(await admin.evaluate(() => document.cookie)).toBe('');
  await expect(admin.getByRole('region', { name: 'Nexus' })).toContainText('Ready');
  await expect(admin.getByRole('region', { name: 'Database' })).toContainText('PostgreSQL');
  await expect(admin.getByRole('region', { name: 'Meety' })).toContainText('On');

  const name = `stack-check-${Date.now()}`;
  await admin.getByRole('link', { name: 'Users' }).click();
  await admin.getByLabel('Login name').fill(name);
  await admin.getByLabel('Display name').fill('Somebody New');
  await press(admin, 'Create');
  await expect(admin.getByRole('heading', { name })).toBeVisible();
  await press(admin, 'Create code');
  const code = (await admin.getByText(/^\w{4}-\w{4}-\w{4}$/).textContent()) ?? '';
  const user = await signedIn(browser, code);
  await expect(admin.getByRole('cell', { name: 'Connected' })).toBeVisible();
  await picture(admin, 'user');

  // The call of the new user is in the overview.
  await user.getByLabel('Find people').fill('stack-check-recipient');
  await user.getByRole('button', { name: 'Audio call to stack-check-recipient' }).click();
  await admin.getByRole('link', { name: 'Overview' }).click();
  await expect(admin.getByRole('cell', { name: 'Somebody New' })).toBeVisible();
  await picture(admin, 'overview');

  // Deleting signs out at once, and the records do not keep the name.
  await admin.goBack();
  await press(admin, 'Delete…');
  await press(admin, 'Delete');
  await expect(user.getByRole('button', { name: 'Sign in' })).toBeVisible();
  await expect(admin.getByRole('heading', { name: 'Users', exact: true })).toBeVisible();
  await admin.getByRole('link', { name: 'Audit records' }).click();
  await expect(admin.getByRole('cell', { name: 'Delete user' }).first()).toBeVisible();
  await expect(admin.getByText(name)).toHaveCount(0);
  await picture(admin, 'audit');

  // With the keyboard alone: sign out, and sign in again.
  const signOut = admin.getByRole('button', { name: 'Sign out' });
  await signOut.focus();
  await admin.keyboard.press('Enter');
  await expect(admin.getByLabel('Name')).toBeFocused();
  await admin.keyboard.type('stack-check');
  await admin.keyboard.press('Tab');
  await admin.keyboard.type(password);
  await admin.keyboard.press('Enter');
  await expect(admin.getByRole('heading', { name: 'Audit records' })).toBeVisible();

  // The administration does not exist at the address of the users.
  expect(new URL(link).origin).not.toBe(new URL(nexusUrl).origin);
  await context.close();
});
