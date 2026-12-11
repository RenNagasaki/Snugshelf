import { expect, test, type APIRequestContext, type BrowserContext, type Page, type Request } from '@playwright/test';
import { addScannedLibrary, apiSignInAdmin, createUser, expectNoAxeViolations, expectStable, removeLibrary, saved, signInForToken } from './helpers';

/**
 * Random carousel (Home F, D152): the choice on `/sections` is stored per user on the server; random with only shelf A
 * ticked shows the random label and only titles of A, also after a reload (new seed); back to newest shows the newest
 * label; reshuffle in random mode sends a new seed and shows slide 1 (Feedback H). Own libraries on `fixtures/media/home-random/{a,b}` and an own user (`createUser`) with access to them only, so
 * titles scanned by specs running next to it never enter its carousel. Project `<run>-home-random` after `<run>-items`.
 */
test.describe.configure({ mode: 'serial' });

const media = process.env.E2E_MEDIA_PATH ?? '';
const shelfA = 'Random Shelf A';
const shelfB = 'Random Shelf B';
const titlesA = ['Orchard Apple', 'Orchard Apricot', 'Orchard Avocado'];
const titlesB = ['Meadow Bluebell', 'Meadow Buttercup'];
const user = { name: 'random-user', password: 'random password 1' };

let api: APIRequestContext;
let adminAuthorization = '';
let context: BrowserContext;
let page: Page;
let authorization = '';
const libraryIds: string[] = [];

/** Every title of the carousel, read slide by slide with the rotation paused. */
async function carouselTitles(region: string): Promise<string[]> {
  const stage = page.getByRole('region', { name: region });
  await expect(stage).toBeVisible();
  const pause = stage.getByRole('button', { name: 'Pause rotation' });
  if (await pause.isVisible()) await pause.click();
  const dots = stage.getByRole('group', { name: 'Choose a title' }).getByRole('button');
  const count = Math.max(1, await dots.count());
  const titles: string[] = [];
  for (let i = 0; i < count; i++) {
    if (count > 1) await dots.nth(i).click();
    titles.push((await stage.locator('.stage-title').textContent()) ?? '');
  }
  return titles;
}

/** `/sections` sits in the settings navigation, whose way back is "Back to app" (D129). */
async function openHome() {
  const back = page.getByRole('banner').getByRole('link', { name: 'Back to app' });
  if (await back.isVisible()) await back.click();
  await page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: 'For you', exact: true }).click();
  await expect(page.getByRole('heading', { name: `Welcome, ${user.name}` })).toBeVisible();
}

async function openSections() {
  await page.getByRole('link', { name: 'Settings', exact: true }).click();
  await page.getByRole('navigation', { name: 'Settings' }).getByRole('link', { name: 'Sections', exact: true }).click();
  await expect(page.getByRole('group', { name: 'Selection' })).toBeVisible();
  await expect(page.getByRole('radio', { name: 'Newest' })).toBeEnabled();
}

test.beforeAll(async ({ browser, playwright, baseURL }) => {
  test.setTimeout(240_000);
  expect(process.env.E2E_MEDIA_PATH, 'E2E_MEDIA_PATH missing').toBeDefined();
  api = await playwright.request.newContext({ baseURL });
  adminAuthorization = await apiSignInAdmin(api);
  libraryIds.push(await addScannedLibrary(api, adminAuthorization, shelfA, 'movies', `${media}/home-random/a`));
  libraryIds.push(await addScannedLibrary(api, adminAuthorization, shelfB, 'movies', `${media}/home-random/b`));
  await createUser(api, adminAuthorization, user.name, user.password, 'user', libraryIds);
  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  authorization = await signInForToken(page, user.name, user.password);
});

test.afterAll(async () => {
  test.setTimeout(120_000);
  if (authorization !== '') {
    const headers = { authorization };
    await api.put('api/v1/users/me/home-carousel', { headers, data: { mode: 'newest', libraryIds: [] } });
    const me = (await (await api.get('api/v1/users/me', { headers })).json()) as { id: string };
    await api.delete(`api/v1/users/${me.id}`, { headers: { authorization: adminAuthorization } });
  }
  await context.close();
  for (const id of libraryIds) await removeLibrary(api, adminAuthorization, id);
  await api.dispose();
});

test('a new user starts on newest; random with only shelf A ticked shows only titles of A', async () => {
  await openHome();
  expect((await carouselTitles('New on your shelf')).sort()).toEqual([...titlesA, ...titlesB].sort());

  await openSections();
  await expect(page.getByRole('radio', { name: 'Newest' })).toBeChecked();
  await expect(page.getByRole('group', { name: 'From these shelves' })).toHaveCount(0);
  await saved(page, () => page.getByRole('radio', { name: 'Random' }).check());
  const shelves = page.getByRole('group', { name: 'From these shelves' });
  await expect(shelves.getByRole('checkbox')).toHaveCount(2);
  await expect(shelves).toContainText('With none ticked, the titles come from the shelves the server sets for everyone.');
  await saved(page, () => shelves.getByRole('checkbox', { name: shelfA }).check());
  await expect(shelves.getByRole('checkbox', { name: shelfA })).toBeChecked();
  await expect(shelves.getByRole('checkbox', { name: shelfB })).not.toBeChecked();
  await expectNoAxeViolations(page);

  await openHome();
  await expect(page.getByRole('region', { name: 'New on your shelf' })).toHaveCount(0);
  expect((await carouselTitles('Picked from your shelf')).sort()).toEqual(titlesA);
});

test('after a reload the carousel still draws only from shelf A, without layout shift', async () => {
  await page.reload();
  await expect(page.getByRole('heading', { name: `Welcome, ${user.name}` })).toBeVisible();
  await page.waitForLoadState('load');
  await expectStable(page);
  const titles = await carouselTitles('Picked from your shelf');
  expect(titles.sort()).toEqual(titlesA);
  expect(titles.filter((t) => titlesB.includes(t))).toEqual([]);
});

test('reshuffle draws a new seed for this page and shows slide 1, the stored choice stays random', async () => {
  const seeds: (string | null)[] = [];
  const onRequest = (request: Request) => {
    const url = new URL(request.url());
    if (url.pathname.endsWith('/api/v1/home')) seeds.push(url.searchParams.get('seed'));
  };
  page.on('request', onRequest);
  try {
    await page.reload();
    const stage = page.getByRole('region', { name: 'Picked from your shelf' });
    await expect(stage).toBeVisible();
    await expect.poll(() => seeds.length).toBeGreaterThan(0);
    const firstSeed = seeds[seeds.length - 1];
    expect(firstSeed).not.toBeNull();

    await stage.getByRole('button', { name: 'Pause rotation' }).click();
    const dots = stage.getByRole('group', { name: 'Choose a title' }).getByRole('button');
    await dots.nth(2).click();
    await expect(dots.nth(2)).toHaveAttribute('aria-current', 'true');
    const controls = stage.locator('.stage-controls > a, .stage-controls > button');
    await expect(controls.nth(0)).toHaveAccessibleName(/^View /);
    await expect(controls.nth(1)).toHaveAccessibleName('Shuffle again');
    await expect(controls.nth(2)).toHaveAccessibleName('Resume rotation');

    const reshuffled = page.waitForResponse((r) => new URL(r.url()).pathname.endsWith('/api/v1/home'));
    await stage.getByRole('button', { name: 'Shuffle again' }).click();
    await reshuffled;
    const seed = seeds[seeds.length - 1];
    expect(seed).not.toBeNull();
    expect(seed).not.toBe(firstSeed);
    await expect(dots.nth(0)).toHaveAttribute('aria-current', 'true');
    const title = (await stage.locator('.stage-title').textContent()) ?? '';
    expect(titlesA).toContain(title);
    await expect(stage.getByRole('link', { name: `View ${title}`, exact: true })).toHaveAttribute('href', /\/item\/[^/]+$/);
    await expectNoAxeViolations(page);
  } finally {
    page.off('request', onRequest);
  }
  const me = (await (await page.request.get('api/v1/users/me', { headers: { authorization } })).json()) as { homeCarousel?: { mode: string } | null };
  expect(me.homeCarousel?.mode).toBe('random');
});

test('switching back to newest shows the newest label again', async () => {
  await openSections();
  await expect(page.getByRole('radio', { name: 'Random' })).toBeChecked();
  await saved(page, () => page.getByRole('radio', { name: 'Newest' }).check());
  await expect(page.getByRole('group', { name: 'From these shelves' })).toHaveCount(0);

  await openHome();
  await expect(page.getByRole('region', { name: 'Picked from your shelf' })).toHaveCount(0);
  expect((await carouselTitles('New on your shelf')).sort()).toEqual([...titlesA, ...titlesB].sort());
});
