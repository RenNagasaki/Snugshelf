import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import { admin, expectNoAxeViolations, signInForToken } from './helpers';

/**
 * Collections (Feedback I, D155 (k)): add a movie to a new manual collection from its detail page, see it on the
 * collection page, save a grid filter as a smart collection, delete both. Needs the library `Movies` with "Big Buck
 * Bunny" from admin.spec.ts, so it runs only in the projects `<run>-items`; without that project it skips itself.
 */
test.describe.configure({ mode: 'serial' });

const film = 'Big Buck Bunny';

let context: BrowserContext | undefined;
let page: Page;
let authorization = '';

const inItemsProject = () => test.info().project.name.endsWith('-items');

test.beforeEach(() => {
  test.skip(!inItemsProject(), 'needs the data of admin.spec.ts (project <run>-items)');
});

test.beforeAll(async ({ browser }) => {
  if (!inItemsProject()) return;
  test.setTimeout(150_000);
  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  authorization = await signInForToken(page, admin.name, admin.password);
});

test.afterAll(async () => {
  if (context === undefined) return;
  const libraries = (await (await page.request.get('api/v1/libraries', { headers: { authorization } })).json()) as { id: string }[];
  for (const library of libraries) {
    const response = await page.request.get(`api/v1/libraries/${library.id}/collections`, { headers: { authorization } });
    if (!response.ok()) continue;
    for (const c of (await response.json()) as { id: string; name: string }[])
      if (c.name.startsWith('E2E ')) await page.request.delete(`api/v1/collections/${c.id}`, { headers: { authorization } });
  }
  await context.close();
});

async function movie(): Promise<{ id: string; libraryId: string }> {
  const response = await page.request.get('api/v1/items?kind=movie', { headers: { authorization } });
  expect(response.ok()).toBe(true);
  const found = ((await response.json()) as { items: { id: string; title: string; libraryId: string }[] }).items.find((i) => i.title === film);
  expect(found, `${film} is missing in GET /items`).toBeDefined();
  return { id: found?.id ?? '', libraryId: found?.libraryId ?? '' };
}

test('a manual collection from the detail page, shown on its page and deleted in two steps', async () => {
  const { id, libraryId } = await movie();
  await page.goto(`item/${id}`);
  await expect(page.getByRole('heading', { name: film })).toBeVisible();
  await page.getByRole('button', { name: `Add ${film} to a collection` }).click();
  const menu = page.getByRole('group', { name: `Add ${film} to a collection` });
  await menu.getByLabel('New collection').fill('E2E picks');
  await menu.getByRole('button', { name: 'Create collection' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Added to E2E picks.' })).toBeVisible();

  const list = (await (await page.request.get(`api/v1/libraries/${libraryId}/collections?itemId=${id}`, { headers: { authorization } })).json()) as {
    id: string;
    name: string;
    containsItem: boolean | null;
  }[];
  const created = list.find((c) => c.name === 'E2E picks');
  expect(created?.containsItem).toBe(true);

  await page.goto(`collections/${created?.id ?? ''}`);
  await expect(page.getByRole('heading', { name: 'E2E picks' })).toBeVisible();
  await expect(page.getByRole('list', { name: 'Titles in E2E picks' }).getByRole('article', { name: film })).toBeVisible();
  await expect(page.getByText('Only for you')).toBeVisible();
  await expectNoAxeViolations(page);

  await page.getByRole('button', { name: 'Delete collection' }).click();
  await page.getByRole('button', { name: 'Yes, delete' }).click();
  await expect(page).toHaveURL(new RegExp(`/library/${libraryId}`));
  const after = await page.request.get(`api/v1/collections/${created?.id ?? ''}`, { headers: { authorization } });
  expect(after.status()).toBe(404);
});

test('a grid filter saved as a smart collection keeps the filter', async () => {
  const { libraryId } = await movie();
  await page.goto(`library/${libraryId}?yearFrom=1900`);
  await page.getByRole('button', { name: 'Save filter as collection' }).click();
  const dialog = page.getByRole('dialog', { name: 'Save filter as collection' });
  await expect(dialog.getByRole('list', { name: 'Filter of the collection' })).toHaveText('From 1900');
  await dialog.getByLabel('Name').fill('E2E since 1900');
  await dialog.getByLabel('For everyone with access to this shelf').check();
  await expectNoAxeViolations(page);
  await dialog.getByRole('button', { name: 'Create collection' }).click();
  await expect(page.getByRole('heading', { name: 'E2E since 1900' })).toBeVisible();
  await expect(page.getByText('For everyone')).toBeVisible();
  await expect(page.getByRole('list', { name: 'Filter of the collection' })).toHaveText('From 1900');
  await expectNoAxeViolations(page);
});

test('an unknown collection shows the not-found state', async () => {
  await page.goto('collections/0193a5d0-0000-7000-8000-000000000000');
  await expect(page.getByRole('heading', { name: 'Collection not found' })).toBeVisible();
});
