import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import { admin, expectNoAxeViolations, openAdmin, openUser, saved, signInForToken, submitPastRateLimit } from './helpers';

/**
 * M1 Welle 2.1 (Plan `m1-web-admin`): Bibliothek anlegen, Scan starten (Fortschritt erscheint auf der Aufgaben-Seite
 * ohne Neuladen, SSE `job`), Einladung mit Bibliotheksauswahl, Zugriff pro User, Fix-Match per ID-Eingabe (ohne
 * TMDB-Key). Läuft je Lauf nach onboarding.spec.ts (Projekte `<lauf>-admin`). Medien: leere .mkv aus
 * e2e/fixtures/media/movies unter E2E_MEDIA_PATH (D66 Punkt 9, lokal von playwright.config.ts angelegt, in der CI /media).
 * Daneben liegt `browse/` für browse.spec.ts, deshalb zeigt die Bibliothek nur auf `movies`.
 */
test.describe.configure({ mode: 'serial' });

const mediaPath = process.env.E2E_MEDIA_PATH ?? '';
const library = 'Movies';
const bob = { name: 'bob', password: 'bob password 1' };
const unknownTitle = 'Nonexistent Snugshelf Test Film';
const unknownFilm = `${unknownTitle} (1901)`;

// Eine Anmeldung für die ganze Datei: Login, Refresh und Einlösen zählen gegen das Limit `auth` (10 je Fenster und IP),
// das die Ersteinrichtung schon zum Teil verbraucht.
let context: BrowserContext;
let page: Page;
let authorization = '';

test.beforeAll(async ({ browser }) => {
  test.setTimeout(150_000);
  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  authorization = await signInForToken(page, admin.name, admin.password);
});

/** Own user language of the setup admin (D162): null follows the server's metadata language, `en` keeps the English UI. */
async function setOwnLanguage(language: 'en' | null) {
  const response = await page.request.put('api/v1/users/me/language', { headers: { authorization }, data: { language } });
  expect(response.status()).toBe(200);
}

test.afterAll(async () => {
  await context.close();
});

test('Bibliothek anlegen und scannen, Fortschritt live auf der Aufgaben-Seite', async () => {
  expect(mediaPath, 'E2E_MEDIA_PATH fehlt').not.toBe('');

  // Aufgaben-Seite in einem zweiten Tab, geladen bevor es den Scan gibt: der Job kommt nur über SSE dazu.
  const jobs = await context.newPage();
  await jobs.goto('admin/jobs');
  await expect(jobs.getByRole('heading', { name: 'Jobs' })).toBeVisible();
  await expectNoAxeViolations(jobs);

  await openAdmin(page, 'Libraries');
  await expect(page.getByText('No libraries yet.')).toBeVisible();
  await page.getByRole('button', { name: 'Add library' }).click();
  const form = page.getByRole('form', { name: 'New library' });
  // m8-ext: the type list and its labels come from GET /library-types.
  const type = form.getByLabel('Type');
  await expect(type.getByRole('option')).toHaveText(['Movies', 'Shows', 'Filler', 'YouTube']);
  await type.selectOption({ label: 'Movies' });
  await form.getByLabel('Name').fill(library);
  await form.getByLabel('Folders').fill(`${mediaPath}/movies`);
  // Seit m1-age liefert rating-countries Tabellen: Auswahl mit dem Standard US (D66 Punkt 10).
  const country = form.getByLabel('Age rating country');
  await expect(country).toHaveValue('US');
  await expect(country.getByRole('option', { name: 'United States (US)' })).toHaveCount(1);
  await expectNoAxeViolations(page);
  await form.getByRole('button', { name: 'Save library' }).click();
  await expect(page.getByText(`Library ${library} saved.`)).toBeVisible();
  await expect(page.getByRole('rowheader', { name: library })).toBeVisible();

  await page.getByRole('button', { name: `Scan ${library}` }).click();
  await expect(page.getByRole('status').filter({ hasText: `Scan of ${library}` })).toContainText('Succeeded');
  await expect(page.getByText('not scanned yet')).toHaveCount(0);
  await expectNoAxeViolations(page);

  const scanRow = jobs.getByRole('row').filter({ hasText: `Library: ${library}` }).filter({ hasText: 'Scan' });
  await expect(scanRow.filter({ hasText: 'Succeeded' }).first()).toBeVisible();
  await expectNoAxeViolations(jobs);
  await jobs.close();
});

test('Einladung mit Bibliotheksauswahl, Zugriff pro User auf der Bibliotheks-Seite', async ({ browser }) => {
  test.setTimeout(150_000);
  await openAdmin(page, 'Users');
  await page.getByRole('group', { name: 'Libraries' }).getByRole('checkbox', { name: library }).check();
  await page.getByRole('button', { name: 'Create invitation' }).click();
  const link = await page.getByLabel('Link', { exact: true }).inputValue();
  expect(link).toMatch(/#\/invite\?code=/);

  const invitee = await browser.newContext({ locale: 'en-US' });
  const other = await invitee.newPage();
  await other.goto(link);
  await other.getByLabel('User name').fill(bob.name);
  await other.getByLabel('New password').fill(bob.password);
  await other.getByLabel('Repeat password').fill(bob.password);
  await submitPastRateLimit(other.getByRole('button', { name: 'Create account' }), other.getByRole('heading', { name: `Welcome, ${bob.name}` }));
  await invitee.close();

  await openAdmin(page, 'Libraries');
  const access = page.getByRole('checkbox', { name: `${bob.name} may see ${library}` });
  await expect(access).toBeChecked();
  await expect(page.getByRole('checkbox', { name: `alice may see ${library}` })).not.toBeChecked();
  await expect(page.getByRole('row', { name: /admin/ }).getByText('Admin, sees all libraries')).toBeVisible();
  await expectNoAxeViolations(page);

  // Gesteuert vom Stand der API: erst nach dem PUT ändert sich das Häkchen, deshalb click statt uncheck/check.
  await access.click();
  await expect(access).not.toBeChecked();
  await expect(access).toBeEnabled();
  await page.reload();
  await expect(access).not.toBeChecked();
  await access.click();
  await expect(access).toBeChecked();
  await expect(access).toBeEnabled();
  await page.reload();
  await expect(access).toBeChecked();
});

test('Users list and detail page: no horizontal scroll at 390 px', async () => {
  const size = page.viewportSize() ?? { width: 1280, height: 720 };
  // The admin navigation sits behind the menu button when narrow: navigate wide, measure narrow.
  const narrowScrollWidth = async () => {
    await page.setViewportSize({ width: 390, height: 844 });
    const width = await page.evaluate(() => document.documentElement.scrollWidth);
    await expectNoAxeViolations(page);
    await page.setViewportSize(size);
    return width;
  };
  await openAdmin(page, 'Users');
  const row = page.getByRole('row').filter({ has: page.getByRole('link', { name: bob.name, exact: true }) });
  await expect(row).toBeVisible();
  await expect(row.locator('button, input, select')).toHaveCount(0);
  expect(await narrowScrollWidth()).toBeLessThanOrEqual(390);

  await openUser(page, bob.name);
  await expect(page.getByRole('group', { name: 'Playback limits' })).toBeVisible();
  expect(await narrowScrollWidth()).toBeLessThanOrEqual(390);
  await page.getByRole('link', { name: 'All users' }).click();
  await expect(page.getByRole('heading', { level: 2, name: 'Users' })).toBeVisible();
});

/** Fix match in the open dialog: without a TMDB key (CI) 503 metadata.provider_unavailable leaves the ID entry. */
async function fixMatchById(name: string, id: string) {
  const dialog = page.getByRole('dialog', { name: `Fix match: ${name}` });
  await expect(
    dialog.getByText('A metadata provider cannot be reached.').or(dialog.getByRole('list', { name: 'Search results' })).or(dialog.getByText('No results.')),
  ).toBeVisible();
  const byId = dialog.getByRole('form', { name: 'Match by ID' });
  if (!(await byId.isVisible())) await dialog.getByRole('button', { name: 'Enter an ID instead' }).click();
  await expectNoAxeViolations(page);
  await byId.getByLabel('Provider').selectOption('tmdb');
  await byId.getByLabel('ID', { exact: true }).fill(id);
  await byId.getByRole('button', { name: 'Apply ID' }).click();
  await expect(page.getByText(`${name} matched, the metadata is being refreshed.`)).toBeVisible();
  await expect(dialog).toHaveCount(0);
}

const contentRow = (title: string) => page.getByRole('table', { name: 'Content' }).getByRole('row').filter({ has: page.getByRole('link', { name: title, exact: true }) });

test('Content overview: unmatched filter, fix match per row, search, sort, row click (D155)', async () => {
  // The former page /admin/unmatched leads to the overview with the filter on.
  await page.goto('admin/unmatched');
  await expect(page).toHaveURL(/admin\/content\?unmatched=true$/);
  await expect(page.getByRole('heading', { level: 2, name: 'Content' })).toBeVisible();
  await expect(page.getByLabel('Library', { exact: true })).toHaveValue(/.+/);
  await expect(page.getByLabel('Unmatched only')).toBeChecked();
  const unknown = contentRow(unknownTitle);
  await expect(unknown).toContainText('Unmatched');
  await expect(contentRow('Big Buck Bunny')).toHaveCount(0);
  await expectNoAxeViolations(page);

  await unknown.getByRole('button', { name: `Fix match for ${unknownFilm}` }).click();
  await fixMatchById(unknownFilm, '603');
  await expect(unknown).toHaveCount(0);
  await expect(page.getByText('All titles of this library are matched.')).toBeVisible();

  await page.getByLabel('Unmatched only').uncheck();
  await expect(contentRow(unknownTitle)).toContainText('Fixed by hand');
  await expect(contentRow(unknownTitle).getByRole('cell').nth(3)).toHaveText('tmdb:603');
  await expect(contentRow('Big Buck Bunny')).toContainText('Matched');
  await expect(contentRow('Big Buck Bunny').getByRole('cell').nth(3)).toHaveText('tmdb:10378');

  await page.getByRole('button', { name: 'Year', exact: true }).click();
  await expect(page).toHaveURL(/sort=year/);
  const titles = page.getByRole('table', { name: 'Content' }).getByRole('rowheader').getByRole('link');
  await expect(titles).toHaveText([unknownTitle, 'Big Buck Bunny']);
  await page.getByRole('button', { name: 'Year', exact: true }).click();
  await expect(titles).toHaveText(['Big Buck Bunny', unknownTitle]);

  await page.getByLabel('Search titles').fill('buck');
  await expect(page).toHaveURL(/q=buck/);
  await expect(titles).toHaveText(['Big Buck Bunny']);
  await expectNoAxeViolations(page);

  await contentRow('Big Buck Bunny').getByRole('cell').nth(1).click();
  await expect(page.getByRole('heading', { level: 2, name: 'Big Buck Bunny' })).toBeVisible();
});

test('Fix match from the detail page (D155)', async () => {
  // The previous test left the detail page of Big Buck Bunny open; its id comes from the path tag {tmdb-10378}.
  await page.getByRole('button', { name: 'Fix match for Big Buck Bunny (2008)' }).click();
  await fixMatchById('Big Buck Bunny (2008)', '10378');
  await openAdmin(page, 'Content');
  await expect(contentRow('Big Buck Bunny')).toContainText('Fixed by hand');
});

test('Sprache der Metadaten für den Server und je Bibliothek (D120)', async () => {
  // With de-DE as server language an unset admin would get the German UI on the next GET /users/me.
  await setOwnLanguage('en');
  await openAdmin(page, 'Server settings');
  const server = page.getByLabel('Metadata language');
  await expect(server).toHaveValue('en-US');
  await expectNoAxeViolations(page);
  await server.selectOption('de-DE');
  await saved(page, () => page.getByRole('button', { name: 'Save' }).click());
  await expect(page.getByRole('status').filter({ hasText: 'Saved.' })).toContainText('Refresh metadata');
  await page.reload();
  await expect(page.getByLabel('Metadata language')).toHaveValue('de-DE');

  await openAdmin(page, 'Libraries');
  await page.getByRole('button', { name: `Edit ${library}` }).click();
  const form = page.getByRole('form', { name: `Edit ${library}` });
  await expect(form.getByLabel('Metadata language')).toHaveValue('');
  await form.getByLabel('Metadata language').selectOption('fr-FR');
  await saved(page, () => form.getByRole('button', { name: 'Save library' }).click());
  await page.reload();
  await page.getByRole('button', { name: `Edit ${library}` }).click();
  const again = page.getByRole('form', { name: `Edit ${library}` });
  await expect(again.getByLabel('Metadata language')).toHaveValue('fr-FR');

  // Zurück auf die Standards, damit folgende Specs englische Metadaten sehen.
  await again.getByLabel('Metadata language').selectOption('');
  await saved(page, () => again.getByRole('button', { name: 'Save library' }).click());
  await openAdmin(page, 'Server settings');
  await page.getByLabel('Metadata language').selectOption('en-US');
  await saved(page, () => page.getByRole('button', { name: 'Save' }).click());
  await setOwnLanguage(null);
});
