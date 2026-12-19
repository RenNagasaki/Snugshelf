import { expect, test, type APIRequestContext, type BrowserContext, type Page, type Route } from '@playwright/test';
import { addScannedLibrary, apiSignInAdmin, createUser, expectNoAxeViolations, removeLibrary, signInForToken } from './helpers';

/**
 * Detail page play (Feedback J scope 9): a series opens the season of its play target, the play button reads "Play" or
 * "Resume" with "From start" by state, the poster shows progress and season/episode of the target, "From start" starts
 * the player at 0. Own library on `fixtures/media/detail-play/shows` (empty episodes S01E01, S02E01, S02E02, S03E01)
 * and an own user with access only to it. The empty files never get a runtime or a position, so the resume and the
 * nothing-to-play states stub `GET /items/{id}/play-target`; the player's `decide` is stubbed with 429 and only its
 * body is read. Runs in `<run>-items` (needs the admin of admin.spec.ts).
 */
test.describe.configure({ mode: 'serial' });

const media = `${process.env.E2E_MEDIA_PATH ?? ''}/detail-play/shows`;
const shelf = 'Detail Play Shows';
const user = { name: 'detail-play-user', password: 'detail play password 1' };

let api: APIRequestContext;
let adminAuthorization = '';
let authorization = '';
let context: BrowserContext | undefined;
let page: Page;
let libraryId = '';
let showId = '';
const seasons = new Map<number, string>();
const episodes = new Map<string, string>();

const inItemsProject = () => test.info().project.name.endsWith('-items');

test.beforeEach(() => {
  test.skip(!inItemsProject(), 'needs the admin of admin.spec.ts (project <run>-items)');
});

interface Listed {
  readonly id: string;
  readonly indexNumber: number | null;
  readonly parentIndexNumber: number | null;
}

async function list(kind: string): Promise<Listed[]> {
  const response = await api.get(`api/v1/items?libraryId=${libraryId}&kind=${kind}`, { headers: { authorization: adminAuthorization } });
  expect(response.ok()).toBe(true);
  return ((await response.json()) as { items: Listed[] }).items;
}

async function markWatched(id: string) {
  const response = await api.put(`api/v1/items/${id}/state`, { headers: { authorization }, data: { watched: true, favorite: null, rating: null, clearRating: null } });
  expect(response.ok(), `PUT state: ${String(response.status())}`).toBe(true);
}

test.beforeAll(async ({ browser, playwright, baseURL }) => {
  if (!inItemsProject()) return;
  test.setTimeout(240_000);
  expect(process.env.E2E_MEDIA_PATH, 'E2E_MEDIA_PATH missing').toBeDefined();
  api = await playwright.request.newContext({ baseURL });
  adminAuthorization = await apiSignInAdmin(api);
  libraryId = await addScannedLibrary(api, adminAuthorization, shelf, 'shows', media);
  const shows = await list('show');
  expect(shows).toHaveLength(1);
  showId = shows[0]?.id ?? '';
  for (const season of await list('season')) if (season.indexNumber !== null) seasons.set(season.indexNumber, season.id);
  for (const episode of await list('episode')) episodes.set(`S${String(episode.parentIndexNumber)}E${String(episode.indexNumber)}`, episode.id);
  expect([...seasons.keys()].sort()).toEqual([1, 2, 3]);
  expect([...episodes.keys()].sort()).toEqual(['S1E1', 'S2E1', 'S2E2', 'S3E1']);
  await createUser(api, adminAuthorization, user.name, user.password, 'user', [libraryId]);
  context = await browser.newContext({ locale: 'en-US', viewport: { width: 1600, height: 900 } });
  page = await context.newPage();
  authorization = await signInForToken(page, user.name, user.password);
  // S1E1 then S2E1 watched: the last played and the first unwatched episode both lie in season 2.
  await markWatched(episodes.get('S1E1') ?? '');
  await markWatched(episodes.get('S2E1') ?? '');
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

test.afterEach(async () => {
  if (inItemsProject()) await page.unrouteAll({ behavior: 'ignoreErrors' });
});

const head = () => page.locator('.item-head');
const seasonSelect = () => page.getByRole('combobox', { name: 'Season' });

/** `decide` answers 429; returns the bodies the player sent. */
async function captureDecide(): Promise<Record<string, unknown>[]> {
  const bodies: Record<string, unknown>[] = [];
  await page.route('**/api/v1/playback/decide', (route: Route) => {
    bodies.push(route.request().postDataJSON() as Record<string, unknown>);
    return route.fulfill({
      status: 429,
      contentType: 'application/problem+json',
      body: JSON.stringify({ code: 'playback.limit_reached', status: 429, title: 'Limit' }),
    });
  });
  return bodies;
}

test('a series opens the season of its play target, "Play" plays the next episode, the poster names it', async () => {
  await page.goto(`item/${showId}`);
  await expect(page.getByRole('heading', { name: 'Detail Play Show', level: 2 })).toBeVisible();
  await expect(seasonSelect()).toHaveValue(seasons.get(2) ?? '');
  await expect(page.getByRole('list', { name: /^Episodes of / }).getByRole('link', { name: /Return/ })).toBeVisible();
  await expect(head().locator('.item-play-target')).toHaveText('Season 2 – Episode 2');
  await expect(head().getByRole('progressbar')).toHaveCount(0);
  await expect(head().getByRole('link', { name: 'From start' })).toHaveCount(0);
  await expectNoAxeViolations(page);

  await head().getByRole('button', { name: 'Play', exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/play/${episodes.get('S2E2') ?? ''}$`));
});

test('the own season choice wins over the opened season', async () => {
  await page.goto(`item/${showId}`);
  await expect(seasonSelect()).toHaveValue(seasons.get(2) ?? '');
  await seasonSelect().selectOption(seasons.get(3) ?? '');
  await expect(page.getByRole('list', { name: /^Episodes of / }).getByRole('link', { name: /Close/ })).toBeVisible();
  await expect(seasonSelect()).toHaveValue(seasons.get(3) ?? '');
});

test('a started target: "Resume" and "From start", progress and caption at the poster; From start plays from 0', async () => {
  const target = episodes.get('S2E2') ?? '';
  await page.route(`**/api/v1/items/${showId}/play-target`, (route) =>
    route.fulfill({
      contentType: 'application/json',
      body: JSON.stringify({ itemId: target, seasonId: seasons.get(2), seasonNumber: 2, episodeNumber: 2, resume: true, positionTicks: 6_000_000_000, runtimeSeconds: 1200, openSeasonId: seasons.get(2) }),
    }),
  );
  // The episode's own state carries the position the player resumes from.
  await page.route(`**/api/v1/items/${target}`, async (route) => {
    const response = await route.fetch();
    const detail = (await response.json()) as { userState: Record<string, unknown> };
    await route.fulfill({ response, json: { ...detail, runtimeSeconds: 1200, userState: { ...detail.userState, positionTicks: 6_000_000_000, watched: false } } });
  });
  const bodies = await captureDecide();

  await page.goto(`item/${showId}`);
  const resume = head().getByRole('button', { name: 'Resume', exact: true });
  await expect(resume).toBeVisible();
  await expect(head().getByRole('button', { name: 'Play', exact: true })).toHaveCount(0);
  const fromStart = head().getByRole('link', { name: 'From start', exact: true });
  await expect(fromStart).toHaveAttribute('href', new RegExp(`/play/${target}\\?start=0$`));
  const progress = head().getByRole('progressbar', { name: '50 % watched' });
  await expect(progress).toHaveAttribute('value', '50');
  await expect(head().locator('.item-play-target')).toHaveText('Season 2 – Episode 2');
  await expectNoAxeViolations(page);

  await fromStart.click();
  await expect(page).toHaveURL(new RegExp(`/play/${target}\\?start=0$`));
  await expect.poll(() => bodies.length).toBe(1);
  expect(bodies[0]?.itemId).toBe(target);
  expect('positionTicks' in (bodies[0] ?? {})).toBe(false);

  await page.goto(`item/${showId}`);
  await head().getByRole('button', { name: 'Resume', exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/play/${target}$`));
  await expect.poll(() => bodies.length).toBe(2);
  expect(bodies[1]?.positionTicks).toBe(6_000_000_000);
});

test('nothing to play (409): the season of the problem body opens and "Play" shows the error', async () => {
  await page.route(`**/api/v1/items/${showId}/play-target`, (route) =>
    route.fulfill({
      status: 409,
      contentType: 'application/problem+json',
      body: JSON.stringify({ code: 'item.nothing_to_play', status: 409, title: 'Nothing to play.', openSeasonId: seasons.get(3) }),
    }),
  );
  await page.goto(`item/${showId}`);
  await expect(seasonSelect()).toHaveValue(seasons.get(3) ?? '');
  await expect(head().locator('.item-play-target')).toHaveCount(0);
  await head().getByRole('button', { name: 'Play', exact: true }).click();
  await expect(head().getByRole('alert')).toContainText('nothing to play');
  await expect(page).toHaveURL(new RegExp(`/item/${showId}$`));
});
