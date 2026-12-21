import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import { admin, createUser, expectNoAxeViolations, signInForToken, stubCatalogue } from './helpers';

/**
 * Navigation D (D150): the sidebar order is set in the reorder mode, stored on the server per user and reaches a second
 * open tab without a reload; the list sits under the heading "Shelves" with the pencil at its end, About is the last
 * entry of the sidebar (Feedback I). The Discover entry "Browse" exists only with a catalogue list: the E2E server has no
 * TMDB key, so the context stubs the lists (`stubCatalogue`, D169 (5)). Needs the admin of onboarding.spec.ts, so it runs in `<run>-items`; resets the order at the end.
 */
test.describe.configure({ mode: 'serial' });

let context: BrowserContext | undefined;
let page: Page;
let authorization = '';

const inItemsProject = () => test.info().project.name.endsWith('-items');

test.beforeEach(() => {
  test.skip(!inItemsProject(), 'needs the admin of the initial setup (project <run>-items)');
});

test.beforeAll(async ({ browser }) => {
  if (!inItemsProject()) return;
  test.setTimeout(150_000);
  context = await browser.newContext({ locale: 'en-US' });
  await stubCatalogue(context);
  page = await context.newPage();
  authorization = await signInForToken(page, admin.name, admin.password);
});

test.afterAll(async () => {
  if (context === undefined) return;
  await page.request.put('api/v1/users/me/sidebar-order', { headers: { authorization }, data: { order: [] } });
  await context.close();
});

const mainNav = (p: Page) => p.getByRole('navigation', { name: 'Main navigation' });
const linkNames = async (p: Page) => (await mainNav(p).getByRole('link').allTextContents()).map((t) => t.trim());

async function savedOrder(): Promise<string[]> {
  const response = await page.request.get('api/v1/users/me', { headers: { authorization } });
  expect(response.ok()).toBe(true);
  return ((await response.json()) as { sidebarOrder?: string[] | null }).sidebarOrder ?? [];
}

test('the reorder mode moves an entry, the order survives a reload and reaches a second tab', async () => {
  await page.goto('');
  await expect(mainNav(page).getByRole('link', { name: 'For you', exact: true })).toBeVisible();
  const before = await linkNames(page);
  expect(before[0]).toBe('For you');
  expect(before[1]).toBe('Browse');

  if (context === undefined) throw new Error('no browser context');
  const other = await context.newPage();
  await other.goto('');
  await expect(mainNav(other).getByRole('link', { name: 'For you', exact: true })).toBeVisible();

  await mainNav(page).getByRole('button', { name: 'Customize sidebar' }).click();
  const list = page.getByRole('list', { name: 'Sidebar order' });
  await expect(list).toBeVisible();
  await expectNoAxeViolations(page);
  const handle = list.getByRole('button', { name: 'Move Playlists', exact: true });
  await handle.focus();
  await page.keyboard.press('Home');
  await expect(page.getByRole('status').filter({ hasText: 'Playlists, position 1' })).toBeAttached();
  await list.getByRole('button', { name: 'Move For you down' }).click();
  await mainNav(page).getByRole('button', { name: 'Done' }).click();

  await expect.poll(async () => (await linkNames(page)).slice(0, 3)).toEqual(['Playlists', 'Browse', 'For you']);
  await expect.poll(savedOrder).toEqual(expect.arrayContaining(['playlists', 'discover', 'home']));
  expect((await savedOrder()).slice(0, 3)).toEqual(['playlists', 'discover', 'home']);

  await expect.poll(async () => (await linkNames(other)).slice(0, 3)).toEqual(['Playlists', 'Browse', 'For you']);

  await page.reload();
  await expect.poll(async () => (await linkNames(page)).slice(0, 3)).toEqual(['Playlists', 'Browse', 'For you']);
  await other.close();
});

test('reset brings back the default order', async () => {
  await page.goto('');
  await mainNav(page).getByRole('button', { name: 'Customize sidebar' }).click();
  await mainNav(page).getByRole('button', { name: 'Reset', exact: true }).click();
  await mainNav(page).getByRole('button', { name: 'Done' }).click();
  await expect.poll(async () => (await linkNames(page)).slice(0, 2)).toEqual(['For you', 'Browse']);
  // Reset keeps saved keys this client has no link for: libraries of parallel projects may come and go meanwhile.
  const hrefs = (await mainNav(page).getByRole('link').evaluateAll((links) => links.map((l) => l.getAttribute('href') ?? ''))).join(' ');
  const shownKeys = async () => (await savedOrder()).filter((key) => !key.startsWith('library:') || hrefs.includes(key.slice('library:'.length)));
  await expect.poll(shownKeys).toEqual([]);
});

test('Devices and My requests are reached through Settings, not through the main list', async () => {
  await page.goto('');
  await expect(mainNav(page).getByRole('link', { name: 'For you', exact: true })).toBeVisible();
  expect(await linkNames(page)).not.toContain('Devices');
  expect(await linkNames(page)).not.toContain('My requests');

  await page.getByRole('link', { name: 'Settings', exact: true }).click();
  const settings = page.getByRole('navigation', { name: 'Settings' });
  await expect(settings).toBeVisible();
  await expectNoAxeViolations(page);

  await settings.getByRole('link', { name: 'Devices', exact: true }).click();
  await expect(page).toHaveURL(/\/devices$/);
  await expect(settings.getByRole('link', { name: 'Devices', exact: true })).toHaveAttribute('aria-current', 'page');

  await settings.getByRole('link', { name: 'My requests', exact: true }).click();
  await expect(page).toHaveURL(/\/requests$/);
  await expect(settings.getByRole('link', { name: 'My requests', exact: true })).toHaveAttribute('aria-current', 'page');
  await expectNoAxeViolations(page);
});

test('Sections are reached through Settings; a stored order that still names them renders the main list without them', async () => {
  const stored = await page.request.put('api/v1/users/me/sidebar-order', { headers: { authorization }, data: { order: ['sections', 'home'] } });
  expect(stored.ok()).toBe(true);
  await page.goto('');
  await expect(mainNav(page).getByRole('link', { name: 'For you', exact: true })).toBeVisible();
  expect((await linkNames(page))[0]).toBe('For you');
  expect(await linkNames(page)).not.toContain('Sections');
  await expect(page.getByRole('link', { name: 'Rearrange shelf' })).toHaveCount(0);

  await page.getByRole('link', { name: 'Settings', exact: true }).click();
  const settings = page.getByRole('navigation', { name: 'Settings' });
  const names = (await settings.getByRole('link').allTextContents()).map((t) => t.trim());
  expect(names.indexOf('Devices')).toBe(names.indexOf('Sections') + 1);
  await settings.getByRole('link', { name: 'Sections', exact: true }).click();
  await expect(page).toHaveURL(/\/sections$/);
  await expect(settings.getByRole('link', { name: 'Sections', exact: true })).toHaveAttribute('aria-current', 'page');
  await expect(page.getByRole('group', { name: 'Selection' })).toBeVisible();
  await expectNoAxeViolations(page);

  await page.request.put('api/v1/users/me/sidebar-order', { headers: { authorization }, data: { order: [] } });
});

test('the heading row Shelves ends with the pencil, the reorder mode shows exactly reset and done there', async () => {
  await page.goto('');
  await expect(mainNav(page).getByRole('link', { name: 'For you', exact: true })).toBeVisible();
  const row = mainNav(page).locator('.sidebar-heading');
  await expect(row.locator('.sidebar-label')).toHaveText('Shelves');
  await expect(row.locator(':scope > :last-child')).toHaveAccessibleName('Customize sidebar');
  await row.getByRole('button', { name: 'Customize sidebar' }).click();
  await expect(page.getByRole('list', { name: 'Sidebar order' })).toBeVisible();
  await expect(row.getByRole('button')).toHaveCount(2);
  expect(await row.getByRole('button').evaluateAll((buttons) => buttons.map((b) => b.getAttribute('aria-label')))).toEqual(['Reset', 'Done']);
  await expect(page.getByRole('list', { name: 'Sidebar order' }).getByRole('button', { name: 'Move For you', exact: true })).toBeFocused();
  await row.getByRole('button', { name: 'Done' }).click();
  await expect(row.getByRole('button', { name: 'Customize sidebar' })).toBeFocused();
});

const footLinks = async (p: Page) => (await p.locator('.sidebar-foot').getByRole('link').allTextContents()).map((t) => t.trim());

test('About is the last entry of the sidebar for an admin and for a user', async ({ browser }) => {
  await page.goto('');
  await expect(mainNav(page).getByRole('link', { name: 'For you', exact: true })).toBeVisible();
  await expect.poll(() => footLinks(page)).toEqual(['Settings', 'Admin', 'About']);

  const user = { name: 'sidebar-user', password: 'sidebar password 1' };
  await createUser(page.request, authorization, user.name, user.password, 'user', null);
  const userContext = await browser.newContext({ locale: 'en-US' });
  try {
    const userPage = await userContext.newPage();
    await signInForToken(userPage, user.name, user.password);
    await expect(mainNav(userPage).getByRole('link', { name: 'For you', exact: true })).toBeVisible();
    await expect.poll(() => footLinks(userPage)).toEqual(['Settings', 'About']);
  } finally {
    await userContext.close();
  }
});
