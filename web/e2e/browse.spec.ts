import { expect, test, type APIRequestContext, type BrowserContext, type Page } from '@playwright/test';
import { admin, expectNoAxeViolations, expectStable, openShelf, signIn, waitForJob } from './helpers';

/**
 * M2 Welle 1 (Plan `m2-browse`): Startseite → Bibliothek → Filter → Film → Serie → Staffel → Episode, axe auf jeder
 * Seite, Rückweg per Zurück-Taste. Medien aus e2e/fixtures/media/browse unter E2E_MEDIA_PATH (lokal und in der CI,
 * neben `movies/` für admin.spec.ts, Ordner überlappungsfrei). Läuft nach admin.spec.ts und den Item-Specs (Projekte
 * `<lauf>-browse`, deren Bibliothek „Movies“ bleibt daneben stehen) und löscht am Ende ihre Bibliotheken.
 */
test.describe.configure({ mode: 'serial' });

const movies = 'Browse Movies';
const shows = 'Browse Shows';

const media = `${process.env.E2E_MEDIA_PATH ?? ''}/browse`;
let api: APIRequestContext;
let token = '';
let context: BrowserContext;
let page: Page;
const libraryIds: string[] = [];

test.beforeAll(async ({ browser, playwright, baseURL }) => {
  test.setTimeout(240_000);
  expect(process.env.E2E_MEDIA_PATH, 'E2E_MEDIA_PATH fehlt').toBeDefined();

  // Die Ersteinrichtung macht onboarding.spec.ts im selben Lauf: warten, bis es den Admin gibt.
  api = await playwright.request.newContext({ baseURL });
  await expect
    .poll(async () => ((await (await api.get('api/v1/system/info')).json()) as { setupRequired: boolean }).setupRequired, { timeout: 120_000 })
    .toBe(false);
  // Anmelden per API für das Anlegen der Bibliotheken. Login teilt das Limit `auth` mit den anderen Dateien: nach 429 warten.
  await expect(async () => {
    const response = await api.post('api/v1/auth/login', { data: { username: admin.name, password: admin.password } });
    expect(response.status()).toBe(200);
    token = ((await response.json()) as { accessToken: string }).accessToken;
  }).toPass({ intervals: [5_000, 10_000, 15_000], timeout: 120_000 });
  const headers = { Authorization: `Bearer ${token}` };
  for (const [name, type] of [
    [movies, 'movies'],
    [shows, 'shows'],
  ] as const) {
    const created = await api.post('api/v1/libraries', { headers, data: { name, type, folders: [`${media}/${type}`] } });
    expect(created.status(), await created.text()).toBe(201);
    const id = ((await created.json()) as { id: string }).id;
    libraryIds.push(id);
    const scan = await api.post(`api/v1/libraries/${id}/scan`, { headers, data: null });
    await waitForJob(api, `Bearer ${token}`, ((await scan.json()) as { jobId: string }).jobId);
  }

  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  await signIn(page, admin.name, admin.password);
});

test.afterAll(async () => {
  await context.close();
  const headers = { Authorization: `Bearer ${token}` };
  for (const id of libraryIds) {
    const response = await api.delete(`api/v1/libraries/${id}`, { headers });
    if (response.status() === 202) await waitForJob(api, `Bearer ${token}`, ((await response.json()) as { jobId: string }).jobId);
  }
  await expect
    .poll(async () => ((await (await api.get('api/v1/libraries', { headers })).json()) as { id: string }[]).filter((l) => libraryIds.includes(l.id)).length, {
      timeout: 60_000,
    })
    .toBe(0);
  await api.dispose();
});

test('Startseite → Bibliothek → Filter → Film, Zurück stellt den Filter her', async () => {
  await page.getByRole('link', { name: 'For you' }).click();
  // Feedback H: sections live in the settings navigation, the header link "Rearrange shelf" is gone.
  await expect(page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: 'Sections', exact: true })).toHaveCount(0);
  await expect(page.getByRole('link', { name: 'Rearrange shelf' })).toHaveCount(0);
  // „Frisch eingeräumt“ je Bibliothek mit ihrem Namen (D121).
  const fresh = page.getByRole('region', { name: 'Fresh on the shelf' });
  await expect(fresh.getByRole('region', { name: movies }).getByRole('article', { name: 'Alpha Browse' })).toBeVisible();
  await expect(fresh.getByRole('region', { name: shows }).getByRole('article', { name: 'Gamma Browse' })).toBeVisible();
  await expect(fresh.getByRole('region', { name: movies }).getByRole('article', { name: 'Gamma Browse' })).toHaveCount(0);
  await expectNoAxeViolations(page);

  await openShelf(page, movies);
  await expect(page.getByRole('heading', { name: movies })).toBeVisible();
  await expect(page.getByRole('status').filter({ hasText: '2 items' })).toBeVisible();
  const grid = page.getByRole('list', { name: `Items in ${movies}` });
  await expect(grid.getByRole('link', { name: /^Alpha Browse/ })).toBeVisible();
  await expect(grid.getByRole('link', { name: /^Beta Browse/ })).toBeVisible();
  await expectNoAxeViolations(page);

  // Filter in der URL: Jahr bis 1990 lässt nur Beta übrig, Pfeiltasten bewegen den Fokus im Raster.
  await page.getByLabel('Year to').fill('1990');
  await page.getByRole('button', { name: 'Apply years' }).click();
  await expect(page).toHaveURL(/yearTo=1990/);
  await expect(page.getByRole('status').filter({ hasText: '1 item' })).toBeVisible();
  await expect(grid.getByRole('link', { name: /^Alpha Browse/ })).toHaveCount(0);
  await page.getByLabel('Year to').fill('');
  await page.getByRole('button', { name: 'Apply years' }).click();
  await expect(page.getByRole('status').filter({ hasText: '2 items' })).toBeVisible();
  await grid.getByRole('link', { name: /^Alpha Browse/ }).focus();
  await page.keyboard.press('ArrowRight');
  await expect(grid.getByRole('link', { name: /^Beta Browse/ })).toBeFocused();
  await page.getByRole('navigation', { name: 'Jump to letter' }).getByRole('link', { name: 'B, 1 item' }).click();
  await expect(page).toHaveURL(/startAt=B/);
  await expect(grid.getByRole('link').first()).toHaveAccessibleName(/Beta Browse/);

  await grid.getByRole('link', { name: /^Beta Browse/ }).click();
  await expect(page.getByRole('heading', { name: 'Beta Browse' })).toBeVisible();
  await expect(page.getByText('1987')).toBeVisible();
  await expectNoAxeViolations(page);

  // M3 0c: „Abspielen“ führt auf die Seite des Players; never played, so "Play" without "From start" (Feedback J).
  await expect(page.getByRole('link', { name: 'From start', exact: true })).toHaveCount(0);
  await page.getByRole('link', { name: 'Play', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Playing Beta Browse' })).toBeVisible();
  await expectNoAxeViolations(page);
  await page.goBack();
  await expect(page.getByRole('heading', { name: 'Beta Browse' })).toBeVisible();

  await page.goBack();
  await expect(page).toHaveURL(/startAt=B/);
  await expect(page.getByRole('navigation', { name: 'Jump to letter' }).getByRole('link', { name: 'B, 1 item' })).toHaveAttribute('aria-current', 'page');
  await page.goBack();
  await expect(page).not.toHaveURL(/startAt/);
  await expect(page.getByRole('status').filter({ hasText: '2 items' })).toBeVisible();
});

test('Scrollen (D128): Sprung im Raster bleibt stehen, neue Seite oben, Zurück stellt die Stelle her, kein Neuladen', async () => {
  // Niedriges Fenster, damit die Seite mit zwei Filmen überhaupt scrollt.
  const size = page.viewportSize();
  await page.setViewportSize({ width: 1280, height: 360 });
  const scrollY = () => page.evaluate(() => window.scrollY);
  try {
    await openShelf(page, movies);
    await expect(page.getByRole('status').filter({ hasText: '2 items' })).toBeVisible();
    await page.evaluate(() => {
      (window as unknown as { spaMarker?: number }).spaMarker = 1;
    });
    const letters = page.getByRole('navigation', { name: 'Jump to letter' });
    await letters.evaluate((el) => {
      el.scrollIntoView({ block: 'start' });
    });
    const atLetters = await scrollY();
    expect(atLetters).toBeGreaterThan(0);

    await letters.getByRole('link', { name: 'B, 1 item' }).click();
    await expect(page).toHaveURL(/startAt=B/);
    const grid = page.getByRole('list', { name: `Items in ${movies}` });
    await expect(grid.getByRole('link').first()).toHaveAccessibleName(/Beta Browse/);
    expect(await scrollY()).toBe(atLetters);

    await page.getByLabel('Descending').check();
    await expect(page).toHaveURL(/desc=true/);
    // Playwright scrollt vor dem Klick zum Ziel: erst dorthin, dann die Stelle merken.
    const poster = grid.getByRole('link', { name: /^Beta Browse/ });
    await poster.scrollIntoViewIfNeeded();
    const beforeOpen = await scrollY();
    expect(beforeOpen).toBeGreaterThan(0);

    await poster.click();
    await expect(page.getByRole('heading', { name: 'Beta Browse' })).toBeVisible();
    expect(await scrollY()).toBe(0);

    await page.goBack();
    await expect(page).toHaveURL(/desc=true/);
    await expect.poll(scrollY).toBe(beforeOpen);
    expect(await page.evaluate(() => (window as unknown as { spaMarker?: number }).spaMarker)).toBe(1);
  } finally {
    if (size !== null) await page.setViewportSize(size);
  }
});

test('Vorladen (D128): Überfahren lädt das Detail vorab, der Klick fragt nicht noch einmal', async () => {
  // Reload on the shelf itself clears the React Query cache: the Start tab on the way there loads the details of its
  // carousel slides, so the detail would already be there.
  await openShelf(page, movies);
  await page.reload();
  const poster = page.getByRole('list', { name: `Items in ${movies}` }).getByRole('link', { name: /^Alpha Browse/ });
  const href = (await poster.getAttribute('href')) ?? '';
  const id = /\/item\/([^/?#]+)/.exec(href)?.[1] ?? '';
  expect(id, href).not.toBe('');
  const detail = new RegExp(`/api/v1/items/${id}(\\?|$)`);
  const requests: string[] = [];
  page.on('request', (request) => {
    if (detail.test(request.url())) requests.push(request.url());
  });

  const preloaded = page.waitForResponse((response) => detail.test(response.url()));
  await poster.hover();
  await preloaded;
  await poster.click();
  await expect(page.getByRole('heading', { name: 'Alpha Browse' })).toBeVisible();
  expect(requests).toHaveLength(1);
});

test('Skelette (D128): Start- und Detailseite laden ohne Sprung (CLS < 0,1)', async () => {
  const home = (await page.getByRole('link', { name: 'For you' }).getAttribute('href')) ?? '/';
  await page.goto(home);
  const fresh = page.getByRole('region', { name: 'Fresh on the shelf' });
  await expect(fresh.getByRole('region', { name: movies }).getByRole('article', { name: 'Alpha Browse' })).toBeVisible();
  // Nicht `networkidle`: die Event-Verbindung `/events` bleibt offen, das Netz wird nie still.
  await page.waitForLoadState('load');
  await expectStable(page);

  const href = (await fresh.getByRole('region', { name: movies }).getByRole('link', { name: /^Alpha Browse/ }).getAttribute('href')) ?? '';
  expect(href).toMatch(/\/item\//);
  await page.goto(href);
  await expect(page.getByRole('heading', { name: 'Alpha Browse' })).toBeVisible();
  await page.waitForLoadState('load');
  await expectStable(page);
});

test('Serie → Episode → Staffel über Brotkrumen', async () => {
  await page.getByRole('link', { name: 'For you' }).click();
  await openShelf(page, shows);
  await page.getByRole('list', { name: `Items in ${shows}` }).getByRole('link', { name: /^Gamma Browse/ }).click();
  await expect(page.getByRole('heading', { name: 'Gamma Browse', level: 2 })).toBeVisible();
  await expect(page.getByRole('region', { name: 'Seasons' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Play', exact: true })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Play', exact: true })).toHaveCount(0);
  const episodes = page.getByRole('list', { name: /^Episodes of / });
  await expect(episodes.getByRole('listitem')).toHaveCount(2);
  await expectNoAxeViolations(page);

  await episodes.getByRole('link').first().click();
  const crumbs = page.getByRole('navigation', { name: 'Breadcrumbs' });
  await expect(crumbs.getByRole('link', { name: 'Gamma Browse' })).toBeVisible();
  await expect(crumbs.getByRole('listitem').nth(1).getByRole('link')).toBeVisible();
  await expect(page.getByText('S01E01')).toBeVisible();
  await expect(page.getByRole('link', { name: 'Play', exact: true })).toBeVisible();
  await expectNoAxeViolations(page);

  await crumbs.getByRole('listitem').nth(1).getByRole('link').click();
  await expect(page.getByRole('heading', { name: 'Episodes' })).toBeVisible();
  await expectNoAxeViolations(page);
  await crumbs.getByRole('link', { name: 'Gamma Browse' }).click();
  await expect(page.getByRole('region', { name: 'Seasons' })).toBeVisible();
});

test('Fächer: eine verschobene Reihenfolge liegt auf dem Server und übersteht das Neuladen', async () => {
  const headers = { Authorization: `Bearer ${token}` };
  const before = (await (await api.get('api/v1/users/me/home-shelves', { headers })).json()) as { shelves: unknown[] };
  const order = () => page.locator('[data-shelf]').evaluateAll((rows) => rows.map((row) => (row as HTMLElement).dataset.shelf ?? ''));
  try {
    await page.getByRole('link', { name: 'Settings', exact: true }).click();
    await page.getByRole('navigation', { name: 'Settings' }).getByRole('link', { name: 'Sections', exact: true }).click();
    const up = page.getByRole('button', { name: 'Move Surprise me up' });
    await expect(up).toBeEnabled();
    const initial = await order();
    const at = initial.indexOf('surprise');
    expect(at).toBeGreaterThan(0);
    const expected = [...initial];
    [expected[at - 1], expected[at]] = [initial[at] ?? '', initial[at - 1] ?? ''];

    const stored = page.waitForResponse((r) => r.url().endsWith('/users/me/home-shelves') && r.request().method() === 'PUT');
    await up.click();
    expect((await stored).status()).toBe(200);
    expect(await order()).toEqual(expected);
    await expect(page.getByRole('button', { name: 'Move Surprise me up' })).toBeFocused();
    await expectNoAxeViolations(page);

    await page.reload();
    await expect(page.getByRole('button', { name: 'Move Surprise me up' })).toBeEnabled();
    expect(await order()).toEqual(expected);

    if (expected.indexOf('surprise') < expected.indexOf('recently-added')) {
      await page.getByRole('banner').getByRole('link', { name: 'Back to app' }).click();
      await page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: 'For you', exact: true }).click();
      const surprise = page.getByRole('region', { name: 'Surprise me' });
      const fresh = page.getByRole('region', { name: 'Fresh on the shelf' });
      await expect(surprise).toBeVisible();
      await expect(fresh).toBeVisible();
      expect((await surprise.boundingBox())?.y ?? 0).toBeLessThan((await fresh.boundingBox())?.y ?? 0);
    }
  } finally {
    await api.put('api/v1/users/me/home-shelves', { headers, data: { shelves: before.shelves } });
  }
});
