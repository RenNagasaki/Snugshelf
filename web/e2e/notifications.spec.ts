import { expect, test, type APIRequestContext, type BrowserContext, type Page } from '@playwright/test';
import { admin, expectNoAxeViolations, signIn, waitForJob } from './helpers';

/**
 * Notification bell (Feedback I, D155): a new episode of a show on the admin's watchlist lands in the bell live,
 * then mark read, mark all read and delete; the switches on /account. Media from e2e/fixtures/media/notifications: a
 * partial scan of season 1 brings the show; after the watchlist entry a partial scan brings season 2, a full scan season 3.
 * Runs in the base projects next to onboarding.spec.ts and removes its library at the end, before `<run>-admin`.
 */
test.describe.configure({ mode: 'serial' });

const library = 'Notify Shows';
const showFolder = `${process.env.E2E_MEDIA_PATH ?? ''}/notifications/shows`;
let api: APIRequestContext;
let authorization = '';
let libraryId = '';
let context: BrowserContext;
let page: Page;

async function scan(folders: string[] | null) {
  const response = await api.post(`api/v1/libraries/${libraryId}/scan`, { headers: { authorization }, data: folders === null ? null : { folders } });
  expect(response.status(), await response.text()).toBe(202);
  await waitForJob(api, authorization, ((await response.json()) as { jobId: string }).jobId);
}

test.beforeAll(async ({ browser, playwright, baseURL }) => {
  test.setTimeout(240_000);
  expect(process.env.E2E_MEDIA_PATH, 'E2E_MEDIA_PATH fehlt').toBeDefined();
  api = await playwright.request.newContext({ baseURL });
  // The initial setup is done by onboarding.spec.ts in the same run: wait for the admin.
  await expect
    .poll(async () => ((await (await api.get('api/v1/system/info')).json()) as { setupRequired: boolean }).setupRequired, { timeout: 120_000 })
    .toBe(false);
  // Login shares the limit `auth` with the other files: wait after 429.
  await expect(async () => {
    const response = await api.post('api/v1/auth/login', { data: { username: admin.name, password: admin.password } });
    expect(response.status()).toBe(200);
    authorization = `Bearer ${((await response.json()) as { accessToken: string }).accessToken}`;
  }).toPass({ intervals: [5_000, 10_000, 15_000], timeout: 120_000 });
  const created = await api.post('api/v1/libraries', { headers: { authorization }, data: { name: library, type: 'shows', folders: [showFolder] } });
  expect(created.status(), await created.text()).toBe(201);
  libraryId = ((await created.json()) as { id: string }).id;
  await scan([`${showFolder}/Notify Show (2020)/Season 01`]);

  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  await signIn(page, admin.name, admin.password);
});

test.afterAll(async () => {
  await context.close();
  const response = await api.delete(`api/v1/libraries/${libraryId}`, { headers: { authorization } });
  if (response.status() === 202) await waitForJob(api, authorization, ((await response.json()) as { jobId: string }).jobId);
  await expect
    .poll(async () => ((await (await api.get('api/v1/libraries', { headers: { authorization } })).json()) as { id: string }[]).some((l) => l.id === libraryId), {
      timeout: 60_000,
    })
    .toBe(false);
  await api.dispose();
});

test('a new episode of a watched show reaches the bell live; read, read all and delete', async () => {
  const bell = page.getByRole('button', { name: /^Notifications/ });
  await expect(bell).toHaveAccessibleName('Notifications');

  const shows = await api.get(`api/v1/items?libraryId=${libraryId}&kind=show`, { headers: { authorization } });
  const show = ((await shows.json()) as { items: { id: string; title: string }[] }).items.find((i) => i.title === 'Notify Show');
  expect(show, 'Notify Show after the partial scan').toBeDefined();
  const state = await api.put(`api/v1/items/${show?.id ?? ''}/state`, { headers: { authorization }, data: { watchlist: true } });
  expect(state.status(), await state.text()).toBe(200);
  const season = (n: number) => `${showFolder}/Notify Show (2020)/Season 0${String(n)}`;
  await scan([season(2)]);

  // Live: the bell counts without a reload; the panel takes the focus.
  await expect(bell).toHaveAccessibleName('Notifications, 1 unread');
  await bell.click();
  const panel = page.getByRole('dialog', { name: 'Notifications' });
  await expect(panel).toBeFocused();
  const second = panel.getByRole('link', { name: 'Notify Show: season 2, episode 1 is now on the shelf.' });
  await expect(second).toHaveAttribute('href', /\/item\/[0-9a-f-]{36}$/);
  await expectNoAxeViolations(page);
  await panel.getByRole('button', { name: 'Mark all read' }).click();
  await expect(bell).toHaveAccessibleName('Notifications');
  await expect(panel.getByRole('button', { name: 'Mark all read' })).toBeDisabled();

  // The full scan adds season 3 while the panel is open; seasons 1 and 2 are not new and notify nobody. Both episodes
  // of the show arrived today, so they share one row that leads to the show.
  await scan(null);
  const group = panel.getByRole('link', { name: 'Notify Show: 2 new episodes are now on the shelf.' });
  await expect(group).toHaveAttribute('href', new RegExp(`/item/${show?.id ?? ''}$`));
  await expect(bell).toHaveAccessibleName('Notifications, 1 unread');
  await expect(panel.getByRole('listitem')).toHaveCount(1);
  await panel.getByRole('button', { name: 'Mark as read' }).click();
  await expect(bell).toHaveAccessibleName('Notifications');
  await page.keyboard.press('Escape');
  await expect(panel).toBeHidden();
  await expect(bell).toBeFocused();

  await bell.click();
  await panel.getByRole('button', { name: 'Delete notification' }).click();
  await panel.getByRole('button', { name: 'Yes, delete' }).click();
  await expect(panel.getByText('Nothing new here.')).toBeVisible();
  const left = await api.get('api/v1/notifications', { headers: { authorization } });
  expect(((await left.json()) as { items: unknown[]; unread: number }).items).toEqual([]);

  // Deleted stays deleted: scanning the same episodes again creates nothing.
  await scan(null);
  await page.reload();
  await page.getByRole('button', { name: 'Notifications' }).click();
  await expect(page.getByRole('dialog', { name: 'Notifications' }).getByText('Nothing new here.')).toBeVisible();
});

test('the switches on /account save per kind', async () => {
  await page.goto('account');
  const aired = page.getByRole('switch', { name: 'Newly aired episodes' });
  await expect(aired).toBeChecked();
  await aired.click();
  await expect(aired).not.toBeChecked();
  await expect.poll(async () => ((await (await api.get('api/v1/users/me/notification-prefs', { headers: { authorization } })).json()) as { off: string[] }).off).toEqual(['episode-aired']);

  await page.reload();
  await expect(page.getByRole('switch', { name: 'Newly aired episodes' })).not.toBeChecked();
  await page.getByRole('switch', { name: 'Newly aired episodes' }).click();
  await expect.poll(async () => ((await (await api.get('api/v1/users/me/notification-prefs', { headers: { authorization } })).json()) as { off: string[] }).off).toEqual([]);
});
