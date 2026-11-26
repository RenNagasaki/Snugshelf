import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import { admin, expectNoAxeViolations, signInForToken } from './helpers';

/**
 * Erscheinungsbild des Servers (D116): Entwurf auf `/admin/appearance`, Veröffentlichen per `PUT /appearance`, nach dem
 * Neuladen gilt es an `<html>` und im Namen der Kopfzeile, auch ohne Anmeldung (Anmeldeseite). axe im hellen Modus.
 * Läuft in `<lauf>-items` nach der Ersteinrichtung, setzt am Ende auf den Standard zurück (eine Anmeldung, Limit `auth`).
 */
test.describe.configure({ mode: 'serial' });

let context: BrowserContext | undefined;
let page: Page;
let authorization = '';

const standard = { accent: 'lilac', mode: 'dark', corners: 'round', headings: 'expressive', serverName: null, homeHero: true };

const inItemsProject = () => test.info().project.name.endsWith('-items');

test.beforeEach(() => {
  test.skip(!inItemsProject(), 'braucht den Admin aus der Ersteinrichtung (Projekt <lauf>-items)');
});

test.beforeAll(async ({ browser }) => {
  if (!inItemsProject()) return;
  test.setTimeout(150_000);
  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  authorization = await signInForToken(page, admin.name, admin.password);
});

test.afterAll(async () => {
  if (context === undefined) return;
  await page.request.put('api/v1/appearance', { headers: { authorization }, data: standard });
  await context.close();
});

test('Design veröffentlichen gilt nach dem Neuladen, auch auf der Anmeldeseite', async ({ browser }) => {
  await page.goto('admin/appearance');
  await expect(page.getByRole('heading', { name: 'Appearance', level: 2 })).toBeVisible();
  const publish = page.getByRole('button', { name: 'Publish for all devices' });
  await expect(publish).toBeDisabled();

  await page.getByRole('button', { name: 'Coral' }).click();
  await page.getByRole('group', { name: 'Base tone' }).getByRole('button', { name: 'Light' }).click();
  await page.getByLabel('Display name of the server').fill('E2E Shelf');
  await expect(page.locator('html')).toHaveAttribute('data-mode', 'dark');
  await publish.click();
  await expect(page.getByRole('status').filter({ hasText: 'Published.' })).toBeVisible();

  await page.reload();
  await expect(page.locator('html')).toHaveAttribute('data-accent', 'coral');
  await expect(page.locator('html')).toHaveAttribute('data-mode', 'light');
  await expect(page.getByRole('banner').getByRole('link', { name: 'E2E Shelf' })).toBeVisible();
  await expectNoAxeViolations(page);
  await page.goto('');
  await expect(page.getByRole('heading', { name: `Welcome, ${admin.name}` })).toBeVisible();
  await expect(page.getByText('New on your shelf')).toBeVisible();
  await expectNoAxeViolations(page);

  const anonymous = await browser.newContext({ locale: 'en-US' });
  try {
    const login = await anonymous.newPage();
    await login.goto(new URL('login', page.url()).toString());
    await expect(login.locator('html')).toHaveAttribute('data-mode', 'light');
    await expect(login.getByRole('banner').getByRole('link', { name: 'E2E Shelf' })).toBeVisible();
  } finally {
    await anonymous.close();
  }
});

test('Stage ausschalten blendet die Bühne der Startseite aus, Verwerfen holt den Stand zurück', async () => {
  await page.goto('admin/appearance');
  const stage = page.getByLabel('Large stage with a recommendation');
  await stage.uncheck();
  await page.getByRole('button', { name: 'Discard' }).click();
  await expect(stage).toBeChecked();

  await stage.uncheck();
  await page.getByRole('button', { name: 'Publish for all devices' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Published.' })).toBeVisible();
  const stored = await page.request.get('api/v1/appearance');
  expect(((await stored.json()) as { homeHero: boolean }).homeHero).toBe(false);

  await page.goto('');
  await expect(page.getByRole('heading', { name: `Welcome, ${admin.name}` })).toBeVisible();
  await expect(page.getByText('New on your shelf')).toHaveCount(0);
});
