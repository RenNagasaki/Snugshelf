import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import { addScannedLibrary, apiSignInAdmin, createAdmin, expectNoAxeViolations, removeLibrary, signInForToken, waitForJob } from './helpers';

/**
 * Lösch-Regeln in der WebUI (M4, Plan `m4-web`, B-1/H-2/M-7): eigene Bibliothek auf e2e/fixtures/media/cleanup/<lauf>
 * (je Lauf getrennt, D115), zwei leere Filme. Regel aus der Vorlage `never-watched-days`, deren Bedingungen enthalten
 * `watchedBy` (ein `arm` scheiterte an D19), deshalb im Editor entfernt und durch `sizeGb < 1` ersetzt (die Fixtures
 * sind leer, kein Historien-Feld, unabhängig von der Dateizeit). Aktion `moveToTrash`, Schonfrist 7: nichts wird fällig,
 * nichts verschoben. `arm` schreibt einen Probe-Namen in den Ordner (die CI gibt `/media/cleanup` dem Server-User).
 * Läuft zuletzt (`<lauf>-cleanup`, nach `<lauf>-import`), weil Kandidaten Home und Karten der übrigen Specs verändern,
 * als eigener Admin `cleanup-admin` (eigenes Kontingent im Limit `api`, `createAdmin`).
 */
test.describe.configure({ mode: 'serial' });

const library = 'Cleanup E2E';
// Eigener Admin: das Limit `api` zählt je User und Minute, der Admin der Ersteinrichtung hat es nach den Specs davor oft aufgebraucht.
const cleaner = { name: 'cleanup-admin', password: 'cleanup admin password 1' };
const template = 'Never watched, added 90 days ago';
const titles = ['Snugshelf Cleanup Alpha', 'Snugshelf Cleanup Beta'] as const;

let context: BrowserContext | undefined;
let page: Page;
let authorization = '';
let libraryId = '';

const inCleanupProject = () => test.info().project.name.endsWith('-cleanup');
const lauf = () => test.info().project.name.replace(/-cleanup$/, '');

test.beforeEach(() => {
  test.skip(!inCleanupProject(), 'braucht die Ersteinrichtung (Projekt <lauf>-cleanup)');
});

test.beforeAll(async ({ browser }) => {
  if (!inCleanupProject()) return;
  // Drei Aufrufe unter dem Limit `auth` (Anmelden, Einlösen, Anmelden), jeder wartet nach 429 bis zu 90 s.
  test.setTimeout(330_000);
  expect(process.env.E2E_MEDIA_PATH, 'E2E_MEDIA_PATH fehlt').toBeDefined();
  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  await createAdmin(page.request, await apiSignInAdmin(page.request), cleaner.name, cleaner.password);
  authorization = await signInForToken(page, cleaner.name, cleaner.password);
  libraryId = await addScannedLibrary(page.request, authorization, library, 'movies', `${process.env.E2E_MEDIA_PATH ?? ''}/cleanup/${lauf()}`);
});

test.afterAll(async () => {
  if (!inCleanupProject()) return;
  if (libraryId !== '') await removeLibrary(page.request, authorization, libraryId);
  await context?.close();
});

const tab = (name: string) => page.getByRole('navigation', { name: 'Automatic cleanup' }).getByRole('link', { name, exact: true });

test('Regel aus Vorlage anlegen, Bedingungen ersetzen, Vorschau, scharf schalten und ausführen', async () => {
  test.setTimeout(120_000);
  await page.goto('admin/cleanup');
  await expect(page.getByRole('heading', { name: 'Rules', exact: true })).toBeVisible();
  await expect(page.getByText('No cleanup rules yet.')).toBeVisible();

  await page.getByRole('button', { name: `From template: ${template}` }).click();
  const dialog = page.getByRole('dialog', { name: `New rule from “${template}”` });
  await expect(dialog.getByLabel('Name', { exact: true })).toHaveValue(template);
  await dialog.getByRole('checkbox', { name: library }).check();
  await expect(dialog.getByLabel('Action')).toHaveValue('moveToTrash');
  await dialog.getByRole('button', { name: 'Create rule' }).click();
  await expect(page.getByRole('heading', { name: `Rule “${template}”` })).toBeVisible();
  await expect(page.getByRole('status').filter({ hasText: /^dry run$/ })).toBeVisible();

  // Beide Bedingungen der Vorlage (watchedBy, addedDaysAgo) raus, sizeGb < 1 rein.
  await page.getByRole('button', { name: 'Remove condition 1' }).click();
  await page.getByRole('button', { name: 'Remove condition 1' }).click();
  await expect(page.getByText('No conditions: the rule matches nothing.')).toBeVisible();
  await page.getByLabel('New condition in All conditions').selectOption('sizeGb');
  await page.getByRole('button', { name: 'Add condition to All conditions' }).click();
  await page.getByLabel('Operator of condition 1').selectOption('<');
  await page.getByLabel('Value of condition 1').fill('1');
  await page.getByLabel('Grace period (days)').fill('7');

  const preview = page.getByRole('region', { name: 'Preview' });
  await expect(preview.getByText('This rule would match 2 items now (0 GB).')).toBeVisible();
  for (const title of titles) await expect(preview.getByRole('link', { name: title })).toBeVisible();

  await page.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.getByText('Rule saved.')).toBeVisible();

  await page.getByRole('button', { name: 'Arm', exact: true }).click();
  await expect(page.getByText(`Arm the rule? Action: Move to trash. Libraries: ${library}. Matches now: 2.`)).toBeVisible();
  await page.getByRole('button', { name: 'Arm now' }).click();
  await expect(page.getByRole('status').filter({ hasText: /^armed since / })).toBeVisible();

  await page.getByRole('button', { name: 'Run now' }).click();
  await expect(page.locator('.job-status').filter({ hasText: 'Succeeded' })).toBeVisible({ timeout: 60_000 });
});

test('Kandidaten warten 7 Tage, Hub „Up for deletion“ und Banner zeigen sie', async () => {
  await tab('Candidates').click();
  const table = page.getByRole('table', { name: 'Candidates' });
  const deleteAt = new Date(Date.now() + 7 * 24 * 3600 * 1000).toLocaleDateString('en-US');
  for (const title of titles) {
    const row = table.getByRole('row').filter({ has: page.getByRole('link', { name: title }) });
    await expect(row).toContainText('waiting');
    await expect(row).toContainText(deleteAt);
    await expect(row).toContainText('Move to trash');
  }

  await page.goto('');
  const hub = page.getByRole('region', { name: 'Up for deletion' });
  for (const title of titles) await expect(hub.getByRole('article', { name: title })).toBeVisible();

  await page.goto('admin/cleanup/candidates');
  await page.getByRole('table', { name: 'Candidates' }).getByRole('link', { name: titles[0] }).click();
  await expect(page.getByText(/^Will be deleted on /)).toBeVisible();
});

test('Behalten: Kandidat wird kept, /keeps listet ihn, danach entfernen', async () => {
  await page.getByRole('button', { name: 'Keep', exact: true }).click();
  await page.getByLabel('Note (optional)').fill('E2E');
  await page.getByRole('button', { name: 'Keep item' }).click();
  await expect(page.getByRole('button', { name: 'Kept without an end – stop keeping', exact: true })).toBeVisible();

  await page.goto('admin/cleanup/candidates');
  const row = page.getByRole('table', { name: 'Candidates' }).getByRole('row').filter({ has: page.getByRole('link', { name: titles[0] }) });
  await expect(row).toContainText('kept');

  await page.goto('keeps');
  await expect(page.getByRole('heading', { name: 'My keep marks' })).toBeVisible();
  await expect(page.getByRole('link', { name: titles[0] })).toBeVisible();
  await expectNoAxeViolations(page);
  await page.getByRole('button', { name: `Stop keeping ${titles[0]}` }).click();
  await expect(page.getByText('You do not keep anything yet.')).toBeVisible();
});

test('axe über alle Unterseiten von /admin/cleanup mit Daten', async () => {
  test.setTimeout(120_000);
  for (const path of ['admin/cleanup/rules', 'admin/cleanup/runs', 'admin/cleanup/candidates', 'admin/cleanup/keeps', 'admin/cleanup/trash']) {
    await page.goto(path);
    await expect(page.locator('main h2').first()).toBeVisible();
    await expectNoAxeViolations(page);
  }
  await page.goto('admin/cleanup/rules');
  await page.getByRole('link', { name: template }).click();
  await expect(page.getByRole('heading', { name: `Rule “${template}”` })).toBeVisible();
  await expect(page.getByText('This rule would match 2 items now (0 GB).')).toBeVisible();
  await expectNoAxeViolations(page);
  await tab('Runs').click();
  await page.getByRole('table', { name: 'Runs' }).getByRole('link').first().click();
  await expect(page.getByRole('heading', { name: `Run of “${template}”` })).toBeVisible();
  await expectNoAxeViolations(page);
});

test('Regel löschen gibt den wartenden Kandidaten frei, der behaltene bleibt kept', async () => {
  await page.goto('admin/cleanup/rules');
  await page.getByRole('link', { name: template }).click();
  await page.getByRole('button', { name: 'Delete rule' }).click();
  await page.getByRole('button', { name: 'Delete', exact: true }).click();
  await expect(page.getByText('No cleanup rules yet.')).toBeVisible();
  await tab('Candidates').click();
  const row = (title: string) => page.getByRole('table', { name: 'Candidates' }).getByRole('row').filter({ has: page.getByRole('link', { name: title }) });
  await expect(row(titles[1])).toContainText('released');
  await expect(row(titles[0])).toContainText('kept');
});

test('Papierkorb: Schonfrist 0 verschiebt im selben Lauf, Zurückholen bringt die Datei zurück', async () => {
  test.setTimeout(120_000);
  const headers = { authorization };
  const created = await page.request.post('api/v1/cleanup/rules', {
    headers,
    data: {
      name: 'Trash now',
      scope: 'movie',
      action: 'moveToTrash',
      libraryIds: [libraryId],
      graceDays: 0,
      conditions: { group: 'and', children: [{ field: 'sizeGb', op: '<', value: 1 }] },
    },
  });
  expect(created.status(), await created.text()).toBe(201);
  const ruleId = ((await created.json()) as { id: string }).id;
  const armed = await page.request.post(`api/v1/cleanup/rules/${ruleId}/arm`, { headers, data: null });
  expect(armed.status(), await armed.text()).toBe(200);
  const run = await page.request.post(`api/v1/cleanup/rules/${ruleId}/run`, { headers, data: null });
  expect(run.status(), await run.text()).toBe(202);
  await waitForJob(page.request, authorization, ((await run.json()) as { jobId: string }).jobId);

  await page.goto('admin/cleanup/candidates');
  // Verschobene Items sind entfernt, die Admin-Liste nennt trotzdem ihren Titel. Die erste Regel hat zu denselben Filmen
  // schon Kandidaten (`released`, `kept`), deshalb Titel und Regel.
  const trashed = page.getByRole('table', { name: 'Candidates' }).getByRole('row').filter({ hasText: 'Trash now' });
  await expect(trashed).toHaveCount(2);
  for (const title of titles) await expect(trashed.filter({ hasText: title })).toContainText('deleted');

  await tab('Trash').click();
  const trash = page.getByRole('table', { name: 'Trash' });
  await expect(trash.getByRole('rowheader', { name: titles[1] })).toBeVisible();
  await expectNoAxeViolations(page);
  // Beide Filme sind verschoben (der behaltene Alpha hat seit „Stop keeping“ keine Markierung mehr), Beta zuerst zurück.
  await trash.getByRole('button', { name: `Restore ${titles[1]}` }).click();
  await expect(trash.getByRole('rowheader', { name: titles[1] })).toHaveCount(0);
  const restore = trash.getByRole('button', { name: /^Restore / });
  for (let left = await restore.count(); left > 0; left--) {
    await restore.first().click();
    await expect(restore).toHaveCount(left - 1);
  }
  await expect(page.getByText('The trash is empty.')).toBeVisible();

  await page.getByLabel('Also restored and purged').check();
  await expect(page.getByRole('table', { name: 'Trash' }).getByRole('row').filter({ hasText: titles[1] })).toContainText('restored on');

  // Regel wieder weg, damit die Bibliothek beim Aufräumen keine scharfe Regel mehr hat.
  const removed = await page.request.delete(`api/v1/cleanup/rules/${ruleId}`, { headers });
  expect(removed.status(), await removed.text()).toBe(204);
});
