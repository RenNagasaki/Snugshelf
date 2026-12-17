import { expect, test, type APIRequestContext, type BrowserContext, type Page } from '@playwright/test';
import { addScannedLibrary, apiSignInAdmin, createUser, expectStable, openShelf, removeLibrary, saved, signInForToken } from './helpers';

/**
 * App-wide backdrop (Look E, D151): the image of the visible home slide stays behind the library and search pages
 * and the translucent sidebar column, comes back after a reload, is missing on the player page and goes away once the
 * user switches it off. Own library on `fixtures/media/backdrop/movies` (one movie with a near-white `fanart.png`) and
 * an own user (`createUser`, own `api` limit) with access to that library only: specs running next to it scan newer
 * titles, so only this keeps its movie in the carousel. Project `<run>-backdrop` after `<run>-items`; the user setting
 * is reset at the end.
 */
test.describe.configure({ mode: 'serial' });

const media = `${process.env.E2E_MEDIA_PATH ?? ''}/backdrop/movies`;
const library = 'Backdrop Movies';
const title = 'Backdrop Bright';
const user = { name: 'backdrop-user', password: 'backdrop password 1' };
const lingerMs = 1_500;

let api: APIRequestContext;
let adminAuthorization = '';
let context: BrowserContext;
let page: Page;
let authorization = '';
let libraryId = '';
let itemId = '';
let slideImageId = '';

const imageIdOf = (src: string | null) => /\/images\/([^/?]+)\?/.exec(src ?? '')?.[1] ?? '';
/** Image id of the top backdrop layer, '' without one. */
const backdropImageId = async () => imageIdOf(await page.locator('.page-backdrop-layer img').last().getAttribute('src', { timeout: 1_000 }).catch(() => null));

test.beforeAll(async ({ browser, playwright, baseURL }) => {
  test.setTimeout(240_000);
  expect(process.env.E2E_MEDIA_PATH, 'E2E_MEDIA_PATH missing').toBeDefined();
  api = await playwright.request.newContext({ baseURL });
  adminAuthorization = await apiSignInAdmin(api);
  libraryId = await addScannedLibrary(api, adminAuthorization, library, 'movies', media);
  await createUser(api, adminAuthorization, user.name, user.password, 'user', [libraryId]);
  const headers = { authorization: adminAuthorization };
  const list = await api.get(`api/v1/items?libraryId=${libraryId}&kind=movie`, { headers });
  const items = ((await list.json()) as { items: { id: string; title: string }[] }).items;
  expect(items.map((i) => i.title)).toEqual([title]);
  itemId = items[0]?.id ?? '';
  await expect
    .poll(async () => {
      const detail = (await (await api.get(`api/v1/items/${itemId}`, { headers })).json()) as { images: { kind: string }[] };
      return detail.images.some((i) => i.kind === 'backdrop');
    }, { timeout: 60_000 })
    .toBe(true);

  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  // Fake timers that keep ticking: `runFor` passes the linger time at once instead of sleeping.
  await page.clock.install();
  authorization = await signInForToken(page, user.name, user.password);
});

test.afterAll(async () => {
  test.setTimeout(120_000);
  const headers = { authorization };
  const me = (await (await api.get('api/v1/users/me', { headers })).json()) as { playbackPrefs: unknown };
  await api.put('api/v1/users/me', { headers, data: { playbackPrefs: me.playbackPrefs, ambientBackdrop: true } });
  await context.close();
  if (libraryId !== '') await removeLibrary(api, adminAuthorization, libraryId);
  await api.dispose();
});

test('the home slide image stays behind the library and search pages, the sidebar lets it through', async () => {
  await page.getByRole('link', { name: 'For you' }).click();
  const stage = page.getByRole('region', { name: 'New on your shelf' });
  await expect(stage).toBeVisible();
  const pause = stage.getByRole('button', { name: 'Pause rotation' });
  if (await pause.isVisible()) await pause.click();
  const dots = stage.getByRole('group', { name: 'Choose a title' }).getByRole('button');
  for (let i = 0; (await stage.locator('.stage-title').textContent()) !== title; i++) {
    expect(i, `${title} is not in the carousel`).toBeLessThan(await dots.count());
    await dots.nth(i).click();
  }
  const slideImage = stage.locator('.stage-image img');
  await expect(slideImage).toHaveAttribute('src', /\/images\//);
  slideImageId = imageIdOf(await slideImage.getAttribute('src'));
  expect(slideImageId).not.toBe('');
  await expect.poll(backdropImageId).toBe(slideImageId);
  // Focal point in the upper part (Feedback I finding 1): a centered crop cut the faces off.
  await expect(slideImage).toHaveCSS('object-position', '50% 25%');
  await expect(page.locator('.page-backdrop-layer img').last()).toHaveCSS('object-position', '50% 25%');

  await openShelf(page, library);
  await expect(page.getByRole('list', { name: `Items in ${library}` })).toBeVisible();
  await page.clock.runFor(lingerMs + 500);
  expect(await backdropImageId()).toBe(slideImageId);
  await expect(page.locator('html')).toHaveAttribute('data-backdrop', '');
  await expect(page.locator('html')).not.toHaveAttribute('data-mode', 'light');
  const columnAlpha = () =>
    page.evaluate(() => {
      const shell = document.querySelector('.app-shell');
      const color = shell === null ? '' : getComputedStyle(shell, '::before').backgroundColor;
      const alpha = /\/\s*([\d.]+)\s*\)$/.exec(color) ?? /^rgba\([^)]*,\s*([\d.]+)\)$/.exec(color);
      return alpha?.[1] === undefined ? 1 : Number(alpha[1]);
    });
  await expect.poll(columnAlpha).toBeLessThan(1);

  await page.getByRole('searchbox', { name: 'Search' }).fill('Bright');
  await expect(page).toHaveURL(/\/search/);
  await page.clock.runFor(lingerMs + 500);
  expect(await backdropImageId()).toBe(slideImageId);
});

test('after a reload on the library page the remembered image shows again without layout shift', async () => {
  await openShelf(page, library);
  await expect(page.getByRole('list', { name: `Items in ${library}` })).toBeVisible();
  await page.reload();
  await expect(page.getByRole('list', { name: `Items in ${library}` })).toBeVisible();
  await expect.poll(backdropImageId).toBe(slideImageId);
  await page.waitForLoadState('load');
  await expectStable(page);
});

test('the player page paints no backdrop', async () => {
  await page.getByRole('list', { name: `Items in ${library}` }).getByRole('link', { name: new RegExp(`^${title}`) }).click();
  await expect(page.getByRole('heading', { name: title, level: 2 })).toBeVisible();
  await page.locator('.item-head').getByRole('link', { name: 'Play', exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/play/${itemId}`));
  await expect(page.locator('.page-backdrop')).toHaveCount(0, { timeout: lingerMs - 500 });
  await expect(page.locator('html')).not.toHaveAttribute('data-backdrop');
});

test('switched off by the user, the library page shows no backdrop after the linger time', async () => {
  await page.goto('account#playback');
  const toggle = page.getByRole('switch', { name: 'Background image across the whole app' });
  await expect(toggle).toBeChecked();
  await saved(page, () => toggle.click());
  await expect(toggle).not.toBeChecked();

  await openShelf(page, library);
  await expect(page.getByRole('list', { name: `Items in ${library}` })).toBeVisible();
  await expect(page.locator('.page-backdrop')).toHaveCount(0, { timeout: lingerMs + 2_000 });
  await expect(page.locator('html')).not.toHaveAttribute('data-backdrop');
  expect(await page.evaluate(() => localStorage.getItem('snugshelf-home-backdrop'))).toBeNull();
});
