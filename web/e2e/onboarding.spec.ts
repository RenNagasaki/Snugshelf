import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';

/**
 * M0 T14, Fertig-Kriterien: Setup → Login → Einladung → Annahme, je Projekt (mit BaseUrl-Präfix, über http://
 * ohne Secure Context inkl. „Einladungslink kopieren“), dazu Passwortwechsel in Tab A, Tab B bleibt angemeldet.
 * Die Tests bauen aufeinander auf (ein frischer Server je Projekt).
 */
test.describe.configure({ mode: 'serial' });

const setupToken = process.env.E2E_SETUP_TOKEN ?? 'e2e-setup-token-0123456789';
const admin = { name: 'admin', password: 'admin password 1' };
const alice = { name: 'alice', password: 'alice password 1', changed: 'alice password 2' };
let inviteLink = '';

async function signIn(page: Page, name: string, password: string) {
  await page.goto('login');
  await page.getByLabel('User name').fill(name);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { name: `Welcome, ${name}` })).toBeVisible();
}

async function expectNoAxeViolations(page: Page) {
  const result = await new AxeBuilder({ page }).analyze();
  expect(result.violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(' ')).join(', ')}`)).toEqual([]);
}

test('Ersteinrichtung, Abmelden und Anmelden', async ({ page, baseURL }) => {
  await page.goto('');
  await expect(page).toHaveURL(/\/setup$/);
  expect(page.url().startsWith(baseURL ?? '')).toBe(true);
  await expectNoAxeViolations(page);

  await page.getByLabel('Setup token').fill(setupToken);
  await page.getByLabel('Admin name').fill(admin.name);
  await page.getByLabel('New password').fill(admin.password);
  await page.getByLabel('Repeat password').fill(admin.password);
  await page.getByRole('button', { name: 'Create admin' }).click();
  await expect(page.getByRole('heading', { name: `Welcome, ${admin.name}` })).toBeVisible();

  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(page).toHaveURL(/\/login$/);
  await expectNoAxeViolations(page);
  await signIn(page, admin.name, admin.password);

  // Nach dem Setup führt /setup zur Startseite, die Ersteinrichtung ist zu.
  await page.goto('setup');
  await expect(page.getByRole('heading', { name: `Welcome, ${admin.name}` })).toBeVisible();
});

test('Einladung erstellen, Link kopieren und annehmen', async ({ page, browser, baseURL }, testInfo) => {
  await signIn(page, admin.name, admin.password);
  const secure = await page.evaluate(() => window.isSecureContext);
  expect(secure).toBe(testInfo.project.name === 'prefix');
  // D36: Admins sehen ohne Secure Context ein Banner.
  await expect(page.getByText('This connection is not a secure context')).toBeVisible({ visible: !secure });

  await page.getByRole('link', { name: 'Users' }).click();
  await page.getByRole('button', { name: 'Create invitation' }).click();
  const linkField = page.getByLabel('Link');
  await expect(linkField).toHaveValue(/#\/invite\?code=/);
  inviteLink = await linkField.inputValue();
  expect(inviteLink.startsWith(baseURL ?? '')).toBe(true);
  await expectNoAxeViolations(page);

  await page.getByRole('button', { name: 'Copy invitation link' }).click();
  if (secure) {
    await expect(page.getByText('Copied to the clipboard.')).toBeVisible();
    // Der Test liest nur nach, was die WebUI über secure.ts kopiert hat.
    // eslint-disable-next-line no-restricted-properties
    expect(await page.evaluate(() => navigator.clipboard.readText())).toBe(inviteLink);
  } else {
    // Ohne Zwischenablage: Feld markiert, Hinweis auf Strg+C.
    await expect(page.getByText('press Ctrl+C')).toBeVisible();
    await expect(linkField).toBeFocused();
    const selected = await linkField.evaluate((el: HTMLInputElement) => el.selectionStart === 0 && el.selectionEnd === el.value.length);
    expect(selected).toBe(true);
  }

  // Annahme in einem anderen Browser-Profil: Code aus dem Fragment, nie in der Adresse danach.
  const invitee = await browser.newContext({ locale: 'en-US' });
  const other = await invitee.newPage();
  await other.goto(inviteLink);
  await expect(other).toHaveURL(/\/invite$/);
  await expect(other.getByLabel('Code')).not.toHaveValue('');
  await other.getByLabel('User name').fill(alice.name);
  await other.getByLabel('New password').fill(alice.password);
  await other.getByLabel('Repeat password').fill(alice.password);
  await other.getByRole('button', { name: 'Create account' }).click();
  await expect(other.getByRole('heading', { name: `Welcome, ${alice.name}` })).toBeVisible();
  expect(other.url()).not.toContain('code=');
  await invitee.close();

  await page.reload();
  await expect(page.getByRole('cell', { name: alice.name, exact: true })).toBeVisible();
});

test('Passwortwechsel in Tab A, Tab B bleibt angemeldet', async ({ browser }) => {
  const context = await browser.newContext({ locale: 'en-US' });
  const tabA = await context.newPage();
  await signIn(tabA, alice.name, alice.password);
  const tabB = await context.newPage();
  await tabB.goto('account');
  await expect(tabB.getByRole('heading', { name: 'Account' })).toBeVisible();

  await tabA.getByRole('link', { name: 'Account' }).click();
  await tabA.getByLabel('Current password').fill(alice.password);
  await tabA.getByLabel('New password').fill(alice.changed);
  await tabA.getByLabel('Repeat password').fill(alice.changed);
  await tabA.getByRole('button', { name: 'Change password' }).click();
  await expect(tabA.getByText('Password changed.')).toBeVisible();

  // Tab B hat noch das alte Access-Token (neue Generation → auth.token_revoked), liest das neue Refresh-Token aus
  // IndexedDB und bleibt angemeldet, ohne Neuladen.
  await tabB.getByRole('link', { name: 'Snugshelf' }).click();
  await expect(tabB.getByRole('heading', { name: `Welcome, ${alice.name}` })).toBeVisible();
  await tabB.getByRole('link', { name: 'Account' }).click();
  await expect(tabB.getByRole('heading', { name: 'Account' })).toBeVisible();
  await expect(tabB).toHaveURL(/\/account$/);

  // Ein anderes Gerät mit dem alten Passwort kommt nicht mehr hinein.
  const device = await browser.newContext({ locale: 'en-US' });
  const stranger = await device.newPage();
  await stranger.goto('login');
  await stranger.getByLabel('User name').fill(alice.name);
  await stranger.getByLabel('Password', { exact: true }).fill(alice.password);
  await stranger.getByRole('button', { name: 'Sign in' }).click();
  await expect(stranger.getByText('User name or password is wrong.')).toBeVisible();
  await device.close();
  await context.close();
});
