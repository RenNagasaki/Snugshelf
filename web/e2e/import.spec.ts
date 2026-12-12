import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import { addScannedLibrary, admin, apiSignInAdmin, createAdmin, expectNoAxeViolations, removeLibrary, signInForToken, submitPastRateLimit } from './helpers';

/**
 * Admin-Seite Import gegen die echten Endpunkte (Nachzug M3.5, Review M-5): Quelle vom Typ `test` (D103, nur mit
 * `Import:TestSource=true`, gesetzt von serve.mjs und im CI-Job e2e, nie im Image), Bibliothek aus
 * e2e/fixtures/media/import/movies. Zuordnung von Bibliothek, Pfad und Account in der WebUI, dann ein DryRun mit
 * Bericht: ein Film trifft per Pfad, einer fehlt (50 % ungematcht, über der Grenze von 2 %). Danach ein ausgeführter
 * Lauf und die manuelle Zuordnung (D49, D104) des fehlenden Films: Die Bibliothek hat ihn unter einem anderen Pfad
 * (Release-Name), also nur als Vorschlag über Titel und Jahr. Läuft zuletzt (`<lauf>-import`, braucht den Admin aus
 * admin.spec.ts als Ziel der Account-Zuordnung) und löscht am Ende ihre Bibliothek. Angemeldet als eigener Admin
 * `import-admin` (`createAdmin`): Das Limit `api` zählt je User und Minute, der Admin der Ersteinrichtung ist am Ende
 * der Kette nah daran (Nachzug m4-web 7d).
 */
test.describe.configure({ mode: 'serial' });

const library = 'Import E2E';
const sourceName = 'Test source';
const importer = { name: 'import-admin', password: 'import admin password 1' };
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
  // Drei Aufrufe unter dem Limit `auth` (Anmelden, Einlösen, Anmelden), jeder wartet nach 429 bis zu 90 s.
  test.setTimeout(330_000);
  expect(process.env.E2E_MEDIA_PATH, 'E2E_MEDIA_PATH fehlt').toBeDefined();
  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  await createAdmin(page.request, await apiSignInAdmin(page.request), importer.name, importer.password);
  authorization = await signInForToken(page, importer.name, importer.password);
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
  // Die Historie gehört dem zugeordneten User (Admin der Ersteinrichtung), nicht dem angemeldeten `import-admin`.
  const history = await page.request.get('api/v1/users/me/history', { headers: { authorization: await apiSignInAdmin(page.request) } });
  expect(JSON.stringify(await history.json())).not.toContain(alpha?.id ?? 'none');
});

/** Wartet, bis der zuletzt gestartete Neuabgleich (Job `import-rematch`) fertig ist. */
async function rematchDone() {
  await expect(page.getByText('Re-match started.')).toBeVisible();
  await expect(page.getByRole('status').filter({ hasText: 'Import re-match:' })).toContainText('Succeeded', { timeout: 60_000 });
}

test('Ausgeführter Lauf, dann manuelle Zuordnung: Vorschlag, Lösen, ohne Treffer, Suche', async () => {
  test.setTimeout(180_000);
  await page.getByLabel('Dry run (report only, writes nothing)').uncheck();
  await page.getByRole('button', { name: 'Start import' }).click();
  await expect(page.getByText('Import started.')).toBeVisible();
  const runs = page.getByRole('table', { name: 'Runs' });
  await expect(runs.getByRole('row').filter({ hasNotText: 'Dry run' }).filter({ hasText: 'Succeeded' })).toHaveCount(1, { timeout: 60_000 });

  const items = page.getByRole('table', { name: 'Source items' });
  const omega = 'Omega Import (1999)';
  await expect(items.getByRole('rowheader', { name: omega })).toBeVisible({ timeout: 30_000 });
  await expect(items.getByRole('rowheader')).toHaveCount(1);

  // Vorschlag (gleicher Titel und gleiches Jahr) bestätigen.
  await page.getByRole('button', { name: `Match ${omega}` }).click();
  const panel = page.getByRole('region', { name: `Match ${omega}` });
  await panel.getByRole('button', { name: `Confirm ${omega}` }).click();
  await rematchDone();
  await expect(page.getByText('No source items for this filter.')).toBeVisible();
  await page.getByLabel('Status', { exact: true }).selectOption({ label: 'Matched' });
  await page.getByLabel('Matched by').selectOption({ label: 'Manual' });
  await expect(items.getByRole('row').filter({ hasText: omega })).toContainText('Matched · Manual');
  await expect(items.getByText(`Item: ${omega}`)).toBeVisible();
  await expectNoAxeViolations(page);

  // Lösen: der lokale Neuabgleich findet über den Pfad nichts, Omega ist wieder offen.
  await page.getByRole('button', { name: `Match ${omega}` }).click();
  await panel.getByRole('button', { name: 'Release manual match' }).click();
  await rematchDone();
  await expect(page.getByText('No source items for this filter.')).toBeVisible();
  await page.getByLabel('Status', { exact: true }).selectOption({ label: 'Unmatched' });
  await page.getByLabel('Matched by').selectOption({ label: 'All' });
  await expect(items.getByRole('row').filter({ hasText: omega })).toContainText('Unmatched · Automatic');

  // Mehrfachauswahl über die Sammel-Route: bewusst ohne Treffer.
  await items.getByRole('checkbox', { name: `Select ${omega}` }).check();
  await page.getByRole('button', { name: 'Mark selection as no match' }).click();
  await rematchDone();
  await expect(items.getByRole('row').filter({ hasText: omega })).toContainText('Unmatched · Manual');

  // Suchen und zuordnen: die Wiedergabe aus der Quelle landet am Film.
  await page.getByRole('button', { name: `Match ${omega}` }).click();
  await expect(panel.getByLabel('Search title')).toHaveValue('Omega Import');
  await panel.getByRole('button', { name: 'Search', exact: true }).click();
  await panel.getByRole('button', { name: `Assign ${omega}` }).click();
  await rematchDone();
  await page.getByLabel('Status', { exact: true }).selectOption({ label: 'Matched' });
  await expect(items.getByRole('row').filter({ hasText: omega })).toContainText('Matched · Manual');

  const list = await page.request.get(`api/v1/items?libraryId=${libraryId}&kind=movie`, { headers: { authorization } });
  const target = ((await list.json()) as { items: { id: string; title: string }[] }).items.find((i) => i.title === 'Omega Import');
  expect(target).toBeDefined();
  // Die Historie gehört dem zugeordneten User (Admin der Ersteinrichtung), nicht dem angemeldeten `import-admin`.
  const history = await page.request.get('api/v1/users/me/history', { headers: { authorization: await apiSignInAdmin(page.request) } });
  expect(JSON.stringify(await history.json())).toContain(target?.id ?? 'none');
});

test('Als neuen Nutzer einladen: Link öffnen, Name aus der Einladung, einlösen, Account zugeordnet (D155 (o))', async ({ browser }) => {
  test.setTimeout(180_000);
  const invitee = { name: 'import-invitee', password: 'import invitee password 1' };
  const account = page.getByLabel('User for admin');
  // The account goes back to "skip" so the invitation is offered; the history imported for the admin stays.
  await account.selectOption({ label: 'Skip' });
  await page.getByRole('button', { name: 'Save mapping' }).click();
  await expect(page.getByText('Mapping saved.')).toBeVisible();

  await page.getByRole('button', { name: 'Invite admin as new user' }).click();
  const result = page.getByRole('region', { name: 'New invitation' });
  const link = await result.getByRole('textbox', { name: 'Link' }).inputValue();
  expect(link).toContain('#/invite?code=');
  await expect(page.getByText(/^Waiting for redemption/)).toBeVisible();

  const inviteeContext = await browser.newContext({ locale: 'en-US' });
  try {
    const inviteePage = await inviteeContext.newPage();
    await inviteePage.goto(link);
    const name = inviteePage.getByLabel('User name');
    await expect(name).toHaveValue('admin');
    await expect(inviteePage.getByText('The name comes from the invitation. You can change it.')).toBeVisible();
    // The preset name is taken by the admin of the first setup, so the invitee picks another one.
    await name.fill(invitee.name);
    await inviteePage.getByLabel('New password').fill(invitee.password);
    await inviteePage.getByLabel('Repeat password').fill(invitee.password);
    await submitPastRateLimit(inviteePage.getByRole('button', { name: 'Create account' }), inviteePage.getByRole('heading', { name: `Welcome, ${invitee.name}` }));
  } finally {
    await inviteeContext.close();
  }

  await page.reload();
  await page.getByRole('button', { name: `Manage ${sourceName}` }).click();
  await expect(account.locator('option:checked')).toHaveText(invitee.name);
  await expect(page.getByRole('button', { name: 'Invite admin as new user' })).toBeHidden();
  await expect(page.getByText(/^Waiting for redemption/)).toBeHidden();
});
