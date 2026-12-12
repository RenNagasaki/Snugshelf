import { expect, test, type APIRequestContext, type BrowserContext, type Page } from '@playwright/test';
import { addScannedLibrary, apiSignInAdmin, createUser, expectNoAxeViolations, removeLibrary, signInForToken } from './helpers';

/**
 * "Surprise me" on For you (D155): an own library on `fixtures/media/surprise/movies` (NFO genre, runtime and rating:
 * Quiet Harbor Drama 95 min 8.0, Loud Carnival Comedy 130 min 6.0) and an own user with access only to it, so titles of
 * other specs never match. A filter that leaves one title opens its detail page, the filters stay after a reload, a
 * filter that leaves none says so inline. Runs in the projects `<run>-items` (needs the admin of admin.spec.ts).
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

test('a filter that leaves one title opens its detail page', async () => {
  const block = await openHome();
  await expect(block.getByLabel('Shelf').getByRole('option')).toHaveText(['All shelves', shelf]);
  await expect(block.getByLabel('Genre').getByRole('option', { name: 'Drama' })).toHaveCount(1);
  await block.getByLabel('Genre').selectOption('Drama');
  await block.getByLabel('Length').selectOption({ label: 'up to 120 min' });
  await block.getByLabel('Minimum rating').selectOption({ label: '7 or more' });
  await expectNoAxeViolations(page);
  await block.getByRole('button', { name: 'Go' }).click();
  await expect(page.getByRole('heading', { name: 'Quiet Harbor', exact: true })).toBeVisible();
});

test('the filters stay after a reload; one that leaves nothing says so', async () => {
  await page.reload();
  const block = await openHome();
  await expect(block.getByLabel('Genre')).toHaveValue('Drama');
  await expect(block.getByLabel('Length')).toHaveValue('120');
  await block.getByLabel('Genre').selectOption('Comedy');
  await block.getByRole('button', { name: 'Go' }).click();
  await expect(block.getByRole('status')).toHaveText('Nothing on your shelves fits these filters.');
  await expect(page.getByRole('heading', { name: `Welcome, ${user.name}` })).toBeVisible();

  await block.getByLabel('Length').selectOption({ label: 'Any length' });
  await block.getByLabel('Minimum rating').selectOption({ label: 'Any rating' });
  await block.getByRole('button', { name: 'Go' }).click();
  await expect(page.getByRole('heading', { name: 'Loud Carnival', exact: true })).toBeVisible();
});
