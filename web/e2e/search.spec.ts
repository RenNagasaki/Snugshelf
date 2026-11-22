import AxeBuilder from '@axe-core/playwright';
import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import { admin, signIn } from './helpers';

/**
 * M2 Welle 1 (Plan `m2-search`): Suchfeld in der Kopfzeile (Taste `/`), Treffer als Karten, mit der Tastatur zur
 * Detailseite. Läuft je Lauf nach admin.spec.ts (Projekte `<lauf>-items`), dort ist die Bibliothek `Movies` mit
 * „Big Buck Bunny (2008)“ aus e2e/fixtures/media gescannt.
 */
test.describe.configure({ mode: 'serial' });

/**
 * Wie `expectNoAxeViolations`, aber ohne die leere Bildfläche `.media-empty`: `ui/Image.tsx` (Welle 0) setzt dort
 * `role="img"` mit leerem `aria-label`, wenn `PosterCard` `alt=""` übergibt (axe `role-img-alt`). Befund für Welle 0b,
 * danach wieder `expectNoAxeViolations` aus helpers.ts.
 */
async function expectNoAxeViolationsOutsideEmptyImages(target: Page) {
  const result = await new AxeBuilder({ page: target }).exclude('.media-empty').analyze();
  expect(result.violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(' ')).join(', ')}`)).toEqual([]);
}

let context: BrowserContext;
let page: Page;

test.beforeAll(async ({ browser }) => {
  test.setTimeout(150_000);
  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  await signIn(page, admin.name, admin.password);
});

test.afterAll(async () => {
  await context.close();
});

test('Suchen über die Kopfzeile, Treffer mit der Tastatur öffnen', async () => {
  const box = page.getByRole('searchbox', { name: 'Search' });
  await page.locator('body').press('/');
  await expect(box).toBeFocused();

  await box.pressSequentially('b');
  await expect(page).toHaveURL(/\/search/);
  await expect(page.getByText('Type at least 2 characters')).toBeVisible();

  await box.pressSequentially('unny');
  const results = page.getByRole('list', { name: 'Search results' });
  const hit = results.getByRole('article', { name: 'Big Buck Bunny' });
  await expect(hit).toBeVisible();
  await expect(page).toHaveURL(/[?&]q=bunny/);
  await expectNoAxeViolationsOutsideEmptyImages(page);

  await box.press('ArrowDown');
  await expect(hit.getByRole('link')).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page).toHaveURL(/\/item\//);
  await expect(page.getByRole('heading', { name: 'Big Buck Bunny' })).toBeVisible();
});

test('Keine Treffer und Neuladen mit ?q=', async () => {
  await page.goto('search?q=zzzqqq');
  await expect(page.getByRole('searchbox', { name: 'Search' })).toHaveValue('zzzqqq');
  await expect(page.getByText('No results for “zzzqqq”.')).toBeVisible();
  await expectNoAxeViolationsOutsideEmptyImages(page);
});
