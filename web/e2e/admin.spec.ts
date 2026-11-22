import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import { admin, expectNoAxeViolations, signIn, submitPastRateLimit } from './helpers';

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
const unknownFilm = 'Nonexistent Snugshelf Test Film (1901)';

// Eine Anmeldung für die ganze Datei: Login, Refresh und Einlösen zählen gegen das Limit `auth` (10 je Fenster und IP),
// das die Ersteinrichtung schon zum Teil verbraucht.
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

test('Bibliothek anlegen und scannen, Fortschritt live auf der Aufgaben-Seite', async () => {
  expect(mediaPath, 'E2E_MEDIA_PATH fehlt').not.toBe('');

  // Aufgaben-Seite in einem zweiten Tab, geladen bevor es den Scan gibt: der Job kommt nur über SSE dazu.
  const jobs = await context.newPage();
  await jobs.goto('admin/jobs');
  await expect(jobs.getByRole('heading', { name: 'Jobs' })).toBeVisible();
  await expectNoAxeViolations(jobs);

  await page.getByRole('link', { name: 'Libraries' }).click();
  await expect(page.getByText('No libraries yet.')).toBeVisible();
  await page.getByRole('button', { name: 'Add library' }).click();
  const form = page.getByRole('form', { name: 'New library' });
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
  await page.getByRole('link', { name: 'Users' }).click();
  await page.getByRole('group', { name: 'Libraries' }).getByRole('checkbox', { name: library }).check();
  await page.getByRole('button', { name: 'Create invitation' }).click();
  const link = await page.getByLabel('Link').inputValue();
  expect(link).toMatch(/#\/invite\?code=/);

  const invitee = await browser.newContext({ locale: 'en-US' });
  const other = await invitee.newPage();
  await other.goto(link);
  await other.getByLabel('User name').fill(bob.name);
  await other.getByLabel('New password').fill(bob.password);
  await other.getByLabel('Repeat password').fill(bob.password);
  await submitPastRateLimit(other.getByRole('button', { name: 'Create account' }), other.getByRole('heading', { name: `Welcome, ${bob.name}` }));
  await invitee.close();

  await page.getByRole('link', { name: 'Libraries' }).click();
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

test('Fix-Match eines ungematchten Items per ID-Eingabe', async () => {
  await page.getByRole('link', { name: 'Unmatched' }).click();
  await expect(page.getByLabel('Library', { exact: true })).toHaveValue(/.+/);
  const row = page.getByRole('row').filter({ has: page.getByRole('rowheader', { name: unknownFilm }) });
  await expect(row).toBeVisible();
  await expectNoAxeViolations(page);

  await row.getByRole('button', { name: `Fix match for ${unknownFilm}` }).click();
  const panel = page.getByRole('region', { name: `Fix match: ${unknownFilm}` });
  // Ohne TMDB-Key (CI) 503 metadata.provider_unavailable → Eingabe einer ID. Mit Key zeigt die Suche Treffer.
  await expect(
    panel.getByText('A metadata provider cannot be reached.').or(panel.getByRole('list', { name: 'Search results' })).or(panel.getByText('No results.')),
  ).toBeVisible();
  const byId = panel.getByRole('form', { name: 'Match by ID' });
  if (!(await byId.isVisible())) await panel.getByRole('button', { name: 'Enter an ID instead' }).click();
  await expectNoAxeViolations(page);
  await byId.getByLabel('Provider').selectOption('tmdb');
  await byId.getByLabel('ID', { exact: true }).fill('603');
  await byId.getByRole('button', { name: 'Apply ID' }).click();

  await expect(page.getByText(`${unknownFilm} matched, the metadata is being refreshed.`)).toBeVisible();
  await expect(page.getByRole('rowheader', { name: unknownFilm })).toHaveCount(0);
  await expectNoAxeViolations(page);
});
