import { expect, test, type APIRequestContext, type BrowserContext, type Locator, type Page } from '@playwright/test';
import { addScannedLibrary, apiSignInAdmin, createUser, expectNoAxeViolations, removeLibrary, signInForToken } from './helpers';

/**
 * "Surprise me" on For you (D155, tile since Feedback J): an own library on `fixtures/media/surprise/movies` (NFO genre,
 * runtime and rating: Quiet Harbor Drama 95 min 8.0, Loud Carnival Comedy 130 min 6.0) and an own user with access only
 * to it, so titles of other specs never match. The tile keeps its filters in a popover and shows the active ones as
 * chips; a filter that leaves one title opens its detail page, the filters stay after a reload, a filter that leaves
 * none says so inline. Runs in the projects `<run>-items` (needs the admin of admin.spec.ts).
 */
test.describe.configure({ mode: 'serial' });

const media = `${process.env.E2E_MEDIA_PATH ?? ''}/surprise/movies`;
const shelf = 'Surprise Shelf';
const user = { name: 'surprise-user', password: 'surprise password 1' };

let api: APIRequestContext;
let adminAuthorization = '';
let context: BrowserContext | undefined;
let page: Page;
let libraryId = '';
let authorization = '';

const inItemsProject = () => test.info().project.name.endsWith('-items');

test.beforeEach(() => {
  test.skip(!inItemsProject(), 'needs the admin of admin.spec.ts (project <run>-items)');
});

test.beforeAll(async ({ browser, playwright, baseURL }) => {
  if (!inItemsProject()) return;
  test.setTimeout(240_000);
  expect(process.env.E2E_MEDIA_PATH, 'E2E_MEDIA_PATH missing').toBeDefined();
  api = await playwright.request.newContext({ baseURL });
  adminAuthorization = await apiSignInAdmin(api);
  libraryId = await addScannedLibrary(api, adminAuthorization, shelf, 'movies', media);
  // The NFO refresh runs as its own job after the scan: wait until both genres are there.
  await expect
    .poll(async () => {
      const facets = await api.get(`api/v1/items/facets?libraryId=${libraryId}`, { headers: { authorization: adminAuthorization } });
      return ((await facets.json()) as { genres: { value: string }[] }).genres.map((g) => g.value).sort();
    }, { timeout: 60_000 })
    .toEqual(['Comedy', 'Drama']);
  await createUser(api, adminAuthorization, user.name, user.password, 'user', [libraryId]);
  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  authorization = await signInForToken(page, user.name, user.password);
});

test.afterAll(async () => {
  if (!inItemsProject()) return;
  test.setTimeout(120_000);
  if (authorization !== '') {
    const me = (await (await api.get('api/v1/users/me', { headers: { authorization } })).json()) as { id: string };
    await api.delete(`api/v1/users/${me.id}`, { headers: { authorization: adminAuthorization } });
  }
  await context?.close();
  if (libraryId !== '') await removeLibrary(api, adminAuthorization, libraryId);
  await api.dispose();
});

async function openHome() {
  await page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: 'For you', exact: true }).click();
  await expect(page.getByRole('heading', { name: `Welcome, ${user.name}` })).toBeVisible();
  return page.getByRole('region', { name: 'Surprise me' });
}

async function openFilters(block: Locator) {
  const toggle = block.getByRole('button', { name: 'Choose filters' });
  await toggle.click();
  const popover = block.getByRole('dialog', { name: 'Surprise me filters' });
  await expect(popover).toBeVisible();
  await expect(toggle).toHaveAttribute('aria-expanded', 'true');
  return popover;
}

const chips = (block: Locator) => block.getByRole('list', { name: 'Active filters' }).getByRole('listitem');

test('the tile is wider than tall, taller than a row and never the full width', async () => {
  const block = await openHome();
  await expect(block.getByText('A random title from your shelves')).toBeVisible();
  const tile = await block.boundingBox();
  const main = await page.getByRole('main').boundingBox();
  expect(tile).not.toBeNull();
  expect(main).not.toBeNull();
  if (tile === null || main === null) return;
  expect(tile.width).toBeGreaterThan(tile.height);
  expect(tile.height).toBeGreaterThan(2 * 44);
  expect(tile.width).toBeLessThan(main.width);
  await expect(block.getByRole('dialog')).toHaveCount(0);
  await expect(block.getByRole('list', { name: 'Active filters' })).toHaveCount(0);
});

test('the filter popover takes the focus and gives it back on Escape and on a click outside', async () => {
  const block = await openHome();
  const toggle = block.getByRole('button', { name: 'Choose filters' });
  let popover = await openFilters(block);
  await expect(popover.getByLabel('Shelf')).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(popover).toHaveCount(0);
  await expect(toggle).toBeFocused();
  await expect(toggle).toHaveAttribute('aria-expanded', 'false');

  popover = await openFilters(block);
  await block.getByText('A random title from your shelves').click();
  await expect(popover).toHaveCount(0);
  await expect(toggle).toBeFocused();
});

test('a filter that leaves one title opens its detail page', async () => {
  const block = await openHome();
  const popover = await openFilters(block);
  await expect(popover.getByLabel('Shelf').getByRole('option')).toHaveText(['All shelves', shelf]);
  await expect(popover.getByLabel('Genre').getByRole('option', { name: 'Drama' })).toHaveCount(1);
  await popover.getByLabel('Genre').selectOption('Drama');
  await popover.getByLabel('Length').selectOption({ label: 'up to 120 min' });
  await popover.getByLabel('Minimum rating').selectOption({ label: '7 or more' });
  await expectNoAxeViolations(page);
  await page.keyboard.press('Escape');
  await expect(chips(block)).toHaveText([/Genre: Drama/, /Length: up to 120 min/, /Minimum rating: 7 or more/]);
  await expectNoAxeViolations(page);
  await block.getByRole('button', { name: 'Go' }).click();
  await expect(page.getByRole('heading', { name: 'Quiet Harbor', exact: true })).toBeVisible();
});

test('the filters stay after a reload; one that leaves nothing says so; a chip takes its filter out', async () => {
  await page.reload();
  const block = await openHome();
  await expect(chips(block)).toHaveText([/Genre: Drama/, /Length: up to 120 min/, /Minimum rating: 7 or more/]);
  const popover = await openFilters(block);
  await expect(popover.getByLabel('Genre')).toHaveValue('Drama');
  await expect(popover.getByLabel('Length')).toHaveValue('120');
  await popover.getByLabel('Genre').selectOption('Comedy');
  await page.keyboard.press('Escape');
  await block.getByRole('button', { name: 'Go' }).click();
  await expect(block.getByRole('status')).toHaveText('Nothing on your shelves fits these filters.');
  await expect(page.getByRole('heading', { name: `Welcome, ${user.name}` })).toBeVisible();

  await block.getByRole('button', { name: 'Take Length: up to 120 min out of the filters' }).click();
  await block.getByRole('button', { name: 'Take Minimum rating: 7 or more out of the filters' }).click();
  await expect(chips(block)).toHaveText([/Genre: Comedy/]);
  await block.getByRole('button', { name: 'Go' }).click();
  await expect(page.getByRole('heading', { name: 'Loud Carnival', exact: true })).toBeVisible();
});
