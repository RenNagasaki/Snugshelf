import { expect, test, type Page, type Route } from '@playwright/test';
import type { components } from '../src/api/schema.gen';
import { addonView } from '../src/addons/testAddons';
import { admin, expectNoAxeViolations, openAdmin, signIn } from './helpers';

/**
 * Admin page Addons (WP 16) against `page.route` stubs of the addon API: the CI e2e job runs the image without fixture
 * addons. A loaded and a failed addon, then remove and undo; a first-party addon with its marker and only the switch.
 * Runs in the projects `<run>-addons` after the base projects and changes nothing on the server.
 */
type AddonView = components['schemas']['AddonView'];

const loaded = addonView();
const failed = addonView({
  id: 'org.example.feeds',
  names: { en: 'Feeds' },
  status: 'failed',
  reason: 'The files changed since the install.',
  trust: 'unsigned',
  keyFingerprint: null,
});
const builtIn = addonView({ id: 'snugshelf.fixture', names: { en: 'Fixture' }, firstParty: true, version: '1.0.0' });

async function stubAddons(page: Page, addons: AddonView[] = [loaded, failed]) {
  const state = new Map<string, AddonView>(addons.map((a) => [a.id, a]));
  const writes: string[] = [];
  const answer = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) });
  const change = (id: string, removePending: boolean): AddonView => {
    const next = { ...(state.get(id) ?? loaded), removePending, restartPending: removePending };
    state.set(id, next);
    return next;
  };
  await page.route('**/api/v1/addons', (route) => {
    const addons = [...state.values()];
    return answer(route, { restartAllowed: false, restartPending: addons.some((a) => a.restartPending), addons });
  });
  await page.route('**/api/v1/addons/*/removal', (route) => {
    const id = decodeURIComponent(new URL(route.request().url()).pathname.split('/').at(-2) ?? '');
    writes.push(`${route.request().method()} ${id}/removal`);
    return answer(route, change(id, false));
  });
  await page.route('**/api/v1/addons/*', (route) => {
    if (route.request().method() !== 'DELETE') return route.fallback();
    const id = decodeURIComponent(new URL(route.request().url()).pathname.split('/').at(-1) ?? '');
    writes.push(`DELETE ${id}`);
    return answer(route, change(id, true));
  });
  return writes;
}

test.beforeAll(async ({ playwright, baseURL }) => {
  test.setTimeout(180_000);
  const api = await playwright.request.newContext({ baseURL });
  // The initial setup is done by onboarding.spec.ts in the same run: wait for the admin.
  await expect
    .poll(async () => ((await (await api.get('api/v1/system/info')).json()) as { setupRequired: boolean }).setupRequired, { timeout: 120_000 })
    .toBe(false);
  await api.dispose();
});

test('lists a loaded and a failed addon, removes one and undoes it', async ({ page }) => {
  const writes = await stubAddons(page);
  await signIn(page, admin.name, admin.password);
  await openAdmin(page, 'Addons');
  await expect(page.getByRole('heading', { name: 'Addons', level: 2 })).toBeVisible();

  const books = page.getByRole('article', { name: 'Books' });
  const feeds = page.getByRole('article', { name: 'Feeds' });
  await expect(books.locator('.tag').first()).toHaveText('Loaded');
  await expect(books.getByText('Signed by key ab12cd34')).toBeVisible();
  await expect(feeds.locator('.tag').first()).toHaveText('Failed');
  await expect(feeds.getByText('Reason: The files changed since the install.')).toBeVisible();
  await expect(page.getByText(/Changes wait for a restart/)).toHaveCount(0);
  await expectNoAxeViolations(page);

  await books.getByRole('button', { name: 'Remove Books' }).click();
  await books.getByRole('button', { name: 'Yes, remove' }).click();
  await expect(books.getByText('Removal pending')).toBeVisible();
  await expect(page.getByText('Changes wait for a restart. Restart the server or its container to apply them.')).toBeVisible();
  await expectNoAxeViolations(page);

  await books.getByRole('button', { name: 'Keep Books' }).click();
  await expect(books.getByText('Removal pending')).toHaveCount(0);
  await expect(books.getByRole('button', { name: 'Remove Books' })).toBeVisible();
  await expect(page.getByText(/Changes wait for a restart/)).toHaveCount(0);
  expect(writes).toEqual(['DELETE org.example.books', 'DELETE org.example.books/removal']);
});

test('marks a first-party addon as built-in without remove, confirm or delete data', async ({ page }) => {
  const writes = await stubAddons(page, [loaded, builtIn]);
  await signIn(page, admin.name, admin.password);
  await openAdmin(page, 'Addons');

  const fixture = page.getByRole('article', { name: 'Fixture' });
  await expect(fixture.getByText('Built-in', { exact: true })).toHaveAttribute('title', 'Comes with Snugshelf. You can disable it, but not remove it.');
  await expect(fixture.getByRole('switch', { name: 'Enabled' })).toBeVisible();
  await expect(fixture.getByRole('button')).toHaveCount(0);
  await expect(page.getByRole('article', { name: 'Books' }).getByRole('button', { name: 'Remove Books' })).toBeVisible();
  await expectNoAxeViolations(page);
  expect(writes).toEqual([]);
});
