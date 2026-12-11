import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import { admin, expectNoAxeViolations, openUser, saved, signInForToken } from './helpers';

/**
 * M2 Welle 1 (Plan `m2-state`): Film als gesehen markieren und zurücknehmen auf der (Stub-)Detailseite, Altersfreigabe
 * eines Users auf seiner Detailseite unter „Users“. Braucht die Bibliothek `Movies` mit „Big Buck Bunny“ und den User `bob` aus
 * admin.spec.ts, läuft deshalb nur in den Projekten `<lauf>-items` (Abhängigkeit auf `<lauf>-admin`). Fehlen sie in
 * playwright.config.ts, überspringt die Datei sich selbst.
 */
test.describe.configure({ mode: 'serial' });

const film = 'Big Buck Bunny';
const bob = 'bob';

let context: BrowserContext | undefined;
let page: Page;
let authorization = '';

const inItemsProject = () => test.info().project.name.endsWith('-items');

test.beforeEach(() => {
  test.skip(!inItemsProject(), 'braucht die Daten aus admin.spec.ts (Projekt <lauf>-items)');
});

test.beforeAll(async ({ browser }) => {
  if (!inItemsProject()) return;
  test.setTimeout(150_000);
  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  // Eine Anmeldung für die ganze Datei (Limit `auth`). Das Token der WebUI dient den API-Abfragen des Tests.
  authorization = await signInForToken(page, admin.name, admin.password);
});

test.afterAll(async () => {
  await context?.close();
});

/** ID eines Films aus `GET /items?kind=movie`, wie eine App sie liest. */
async function movieId(title: string): Promise<string> {
  const response = await page.request.get('api/v1/items?kind=movie', { headers: { authorization } });
  expect(response.ok()).toBe(true);
  const body = (await response.json()) as { items: { id: string; title: string }[] };
  const found = body.items.find((i) => i.title === title);
  expect(found, `${title} fehlt in GET /items`).toBeDefined();
  return found?.id ?? '';
}

test('Film als gesehen markieren, Bewertung und Favorit, zurücknehmen', async () => {
  const id = await movieId(film);
  await page.goto(`item/${id}`);
  await expect(page.getByRole('heading', { name: film })).toBeVisible();
  const status = page.getByRole('group', { name: 'Your status' });
  const watched = status.getByRole('button', { name: 'Watched', exact: true });
  await expect(watched).toHaveAttribute('aria-pressed', 'false');
  await expectNoAxeViolations(page);

  // Die Anzeige zeigt den Stand vorab, der Reload unten bräche einen laufenden PUT ab: auf jede Antwort warten.
  await saved(page, () => watched.click());
  await expect(watched).toHaveAttribute('aria-pressed', 'true');
  await saved(page, () => status.getByRole('button', { name: '4 stars' }).click());
  await saved(page, () => status.getByRole('button', { name: 'Top shelf' }).click());
  await expect(status.getByRole('button', { name: 'Top shelf' })).toHaveAttribute('aria-pressed', 'true');
  await expect(status.getByRole('button', { name: '4 stars' })).toHaveAttribute('aria-pressed', 'true');
  await expectNoAxeViolations(page);

  // Stand des Servers, nicht nur der Anzeige.
  await page.reload();
  await expect(watched).toHaveAttribute('aria-pressed', 'true');
  await expect(status.getByRole('button', { name: '4 stars' })).toHaveAttribute('aria-pressed', 'true');
  const state = await page.request.get(`api/v1/items/${id}`, { headers: { authorization } });
  expect(((await state.json()) as { userState: { playCount: number } }).userState.playCount).toBe(1);

  await saved(page, () => watched.click());
  await expect(watched).toHaveAttribute('aria-pressed', 'false');
  await saved(page, () => status.getByRole('button', { name: 'Remove rating' }).click());
  await saved(page, () => status.getByRole('button', { name: 'Top shelf' }).click());
  await page.reload();
  await expect(watched).toHaveAttribute('aria-pressed', 'false');
  await expect(status.getByRole('button', { name: 'Top shelf' })).toHaveAttribute('aria-pressed', 'false');
  await expect(status.getByRole('button', { name: 'Remove rating' })).toHaveCount(0);
});

test('Admin setzt die Altersfreigabe eines Users', async () => {
  await openUser(page, admin.name);
  await expect(page.getByText('Admins see every title, have every request right and may always create channels.')).toBeVisible();
  await expect(page.getByLabel('Highest age rating', { exact: true })).toHaveCount(0);

  await openUser(page, bob);
  const maxAge = page.getByLabel('Highest age rating', { exact: true });
  const unrated = page.getByLabel('Titles without an age rating', { exact: true });
  await expect(maxAge).toHaveValue('');
  await expectNoAxeViolations(page);

  await saved(page, () => maxAge.selectOption({ label: 'up to 12' }));
  await saved(page, () => unrated.selectOption({ label: 'hide unrated' }));
  await expect(maxAge).toHaveValue('12');
  await page.reload();
  await expect(maxAge).toHaveValue('12');
  await expect(unrated).toHaveValue('hide');
  await expectNoAxeViolations(page);

  await saved(page, () => maxAge.selectOption({ label: 'no limit' }));
  await page.reload();
  await expect(maxAge).toHaveValue('');
});
