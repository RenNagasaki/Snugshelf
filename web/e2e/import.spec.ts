import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import { addScannedLibrary, admin, expectNoAxeViolations, removeLibrary, signInForToken } from './helpers';

/**
 * Admin-Seite Import gegen die echten Endpunkte (Nachzug M3.5, Review M-5): Quelle vom Typ `test` (D103, nur mit
 * `Import:TestSource=true`, gesetzt von serve.mjs und im CI-Job e2e, nie im Image), Bibliothek aus
 * e2e/fixtures/media/import/movies. Zuordnung von Bibliothek, Pfad und Account in der WebUI, dann ein DryRun mit
 * Bericht: ein Film trifft per Pfad, einer fehlt (50 % ungematcht, über der Grenze von 2 %). Läuft zuletzt
 * (`<lauf>-import`, braucht den Admin aus admin.spec.ts) und löscht am Ende ihre Bibliothek; ein DryRun schreibt nichts.
 */
test.describe.configure({ mode: 'serial' });

const library = 'Import E2E';
const sourceName = 'Test source';
const media = `${process.env.E2E_MEDIA_PATH ?? ''}/import/movies`;

let context: BrowserContext | undefined;
let page: Page;
let authorization = '';
let libraryId = '';

const inImportProject = () => test.info().project.name.endsWith('-import');

test.beforeEach(() => {
  test.skip(!inImportProject(), 'braucht den Admin aus admin.spec.ts (Projekt <lauf>-import)');
});

test.beforeAll(async ({ browser }) => {
  if (!inImportProject()) return;
  test.setTimeout(180_000);
  expect(process.env.E2E_MEDIA_PATH, 'E2E_MEDIA_PATH fehlt').toBeDefined();
  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  authorization = await signInForToken(page, admin.name, admin.password);
  libraryId = await addScannedLibrary(page.request, authorization, library, 'movies', media);
  // Anlegen per API wie eine App: die Auswahl der WebUI kennt nur echte Quellen-Typen.
  const created = await page.request.post('api/v1/import/sources', {
    headers: { authorization },
    data: { type: 'test', name: sourceName, url: 'http://test-source.invalid/', token: null },
  });
  expect(created.status(), await created.text()).toBe(201);
});

test.afterAll(async () => {
  if (!inImportProject()) return;
  if (libraryId !== '') await removeLibrary(page.request, authorization, libraryId);
  await context?.close();
});

test('Quelle zuordnen, DryRun starten, Bericht mit Quote und ungematchtem Film', async () => {
  test.setTimeout(120_000);
  await page.goto('admin/import');
  await expect(page.getByRole('heading', { name: 'Import', exact: true })).toBeVisible();
  await page.getByRole('button', { name: `Manage ${sourceName}` }).click();
  await expect(page.getByText(/Source reachable/)).toBeVisible();

  // Bibliothek und Pfad-Mapping (Schritt 2).
  await page.getByLabel('Test movies').selectOption({ label: library });
  await page.getByRole('button', { name: 'Add mapping' }).click();
  await page.getByLabel('Source path 1').fill('/test-source/movies');
  await page.getByLabel('Snugshelf path 1').fill(media);
  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByText(`${sourceName} saved.`)).toBeVisible();

  // Account der Quelle → Admin (der Vorschlag gleichen Namens wird nicht still übernommen).
  const account = page.getByLabel('User for admin');
  await expect(account).toBeVisible();
  await expect(page.getByText('Suggestion: admin')).toBeVisible();
  await account.selectOption({ label: admin.name });
  await page.getByRole('button', { name: 'Save mapping' }).click();
  await expect(page.getByText('Mapping saved.')).toBeVisible();

  // DryRun ist Standard.
  await expect(page.getByLabel('Dry run (report only, writes nothing)')).toBeChecked();
  await page.getByRole('button', { name: 'Start dry run' }).click();
  await expect(page.getByText('Dry run started.')).toBeVisible();
  const runs = page.getByRole('table', { name: 'Runs' });
  const row = runs.getByRole('row').filter({ hasText: 'Dry run' }).first();
  await expect(row.getByText('Succeeded')).toBeVisible({ timeout: 60_000 });

  await row.getByRole('button', { name: /Open report/ }).click();
  await expect(page.getByRole('heading', { name: 'Report' })).toBeVisible();
  const libraries = page.getByRole('table', { name: 'Per library' });
  await expect(libraries.getByRole('rowheader')).toHaveText('Test movies');
  await expect(libraries.getByText('above 2 %')).toBeVisible();
  const users = page.getByRole('table', { name: 'Per user' });
  await expect(users.getByRole('rowheader')).toHaveText(admin.name);
  const unmatched = page.getByRole('table', { name: 'Unmatched items' });
  await expect(unmatched.getByRole('rowheader')).toHaveText('Omega Import');
  await expect(unmatched.getByText('No match')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Download CSV' })).toBeVisible();
  await expectNoAxeViolations(page);

  // DryRun schreibt nichts: keine Wiedergabe am getroffenen Film.
  const items = await page.request.get(`api/v1/items?libraryId=${libraryId}&kind=movie`, { headers: { authorization } });
  const alpha = ((await items.json()) as { items: { id: string; title: string }[] }).items.find((i) => i.title.startsWith('Alpha Import'));
  expect(alpha).toBeDefined();
  const history = await page.request.get('api/v1/users/me/history', { headers: { authorization } });
  expect(JSON.stringify(await history.json())).not.toContain(alpha?.id ?? 'none');
});
