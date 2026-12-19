import { expect, test, type APIRequestContext, type BrowserContext, type Locator, type Page, type Route } from '@playwright/test';
import { addScannedLibrary, admin, apiSignInAdmin, expectNoAxeViolations, removeLibrary, signIn } from './helpers';

/**
 * Queue button of the normal player (plan `unified-player`): the season of an episode, the playlist of `?playlist=`, no
 * button for a movie without playlist; picking an entry keeps the view. `decide` is mocked like in `player.spec.ts`
 * (no real media), libraries `Player Queue Shows`/`Player Queue Movies` on `fixtures/media/player-queue`, projects
 * `<run>-playback`.
 */
test.describe.configure({ mode: 'serial' });

const media = `${process.env.E2E_MEDIA_PATH ?? ''}/player-queue`;
const fakeSession = '00000000-0000-4000-8000-00000000e2e2';

interface Card {
  readonly id: string;
  readonly title: string;
  readonly indexNumber: number | string | null;
}

let api: APIRequestContext;
let authorization = '';
let context: BrowserContext;
let page: Page;
let showsId = '';
let moviesId = '';
let playlistId: string | null = null;
let episodes: Card[] = [];
let movie: Card = { id: '', title: '', indexNumber: null };

async function items(libraryId: string, kind: string): Promise<Card[]> {
  const list = await api.get(`api/v1/items?libraryId=${libraryId}&kind=${kind}`, { headers: { authorization } });
  expect(list.status(), await list.text()).toBe(200);
  return ((await list.json()) as { items: Card[] }).items;
}

test.beforeAll(async ({ browser, playwright, baseURL }) => {
  test.setTimeout(240_000);
  expect(process.env.E2E_MEDIA_PATH, 'E2E_MEDIA_PATH missing').toBeDefined();
  api = await playwright.request.newContext({ baseURL });
  authorization = await apiSignInAdmin(api);
  showsId = await addScannedLibrary(api, authorization, 'Player Queue Shows', 'shows', `${media}/shows`);
  moviesId = await addScannedLibrary(api, authorization, 'Player Queue Movies', 'movies', `${media}/movies`);
  episodes = (await items(showsId, 'episode')).sort((a, b) => Number(a.indexNumber) - Number(b.indexNumber));
  expect(episodes.map((e) => Number(e.indexNumber)), 'episodes of Queue Show').toEqual([1, 2, 3]);
  const movies = await items(moviesId, 'movie');
  expect(movies.map((m) => m.title)).toEqual(['Queue Movie']);
  movie = movies[0] ?? movie;

  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  await signIn(page, admin.name, admin.password);
});

test.afterAll(async () => {
  test.setTimeout(180_000);
  await context.close();
  if (playlistId !== null) await api.delete(`api/v1/playlists/${playlistId}`, { headers: { authorization } });
  await removeLibrary(api, authorization, showsId);
  await removeLibrary(api, authorization, moviesId);
  await api.dispose();
});

const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) });

/** `decide` answers a remux session whose manifest is refused with 429 (limit): the player stays paused with controls. */
test.beforeEach(async () => {
  await page.route('**/api/v1/playback/decide', (route) =>
    json(route, {
      sessionId: fakeSession,
      mode: 'remux',
      reasons: ['container_unsupported'],
      streamUrl: `api/v1/stream/${fakeSession}/e2e-token/master.m3u8`,
      subtitles: [],
      startPositionTicks: 0,
      audioTracks: [],
      subtitleTracks: [],
      audioStreamId: null,
      subtitleStreamId: null,
      subtitleBurned: false,
    }),
  );
  await page.route(`**/api/v1/stream/${fakeSession}/**`, (route) => json(route, { code: 'playback.limit_reached' }, 429));
  await page.route(`**/api/v1/sessions/${fakeSession}**`, (route) => json(route, { id: fakeSession, itemId: episodes[0]?.id, mode: 'remux', state: 'dormant', blockedBy: 'limit' }));
});

test.afterEach(async () => {
  await page.unrouteAll({ behavior: 'ignoreErrors' });
});

const bar = () => page.locator('.player-bar');
const overlay = (label: string) => page.locator('.player-stage').getByRole('region', { name: `List: ${label}` });
const card = (label: string) => page.locator(`aside.player-queue-card[aria-label="List: ${label}"]`);
const titlesOf = (list: Locator) => list.locator('.player-queue-title');
const current = (list: Locator) => list.locator('li[aria-current="true"]');
/** The title text of an entry: number prefix and title in one span. */
const entryText = (number: number, title: string) => `${String(number)}${title}`;

async function open(path: string) {
  await page.goto(path);
  await expect(page.getByRole('heading', { name: /^Playing / })).toBeVisible();
}

test('season queue: the button focuses the card in page view, opens the overlay in window view, picking keeps the view', async () => {
  const [first, second, third] = episodes as [Card, Card, Card];
  await open(`play/${second.id}`);
  const seasonButton = bar().getByRole('button', { name: 'Season', exact: true });
  const pageCard = card('Season');
  await expect(titlesOf(pageCard)).toHaveText([entryText(1, first.title), entryText(2, second.title), entryText(3, third.title)]);
  await expect(current(pageCard)).toContainText(second.title);
  await expect(seasonButton).not.toHaveAttribute('aria-expanded');
  await expect(seasonButton).toHaveAttribute('aria-controls', (await pageCard.getAttribute('id')) ?? 'missing id');
  await expectNoAxeViolations(page);

  // Page view: no overlay (the stage is too small), the card takes the focus.
  await seasonButton.click();
  await expect(pageCard).toBeFocused();
  await expect(page.locator('.player-stage .player-queue')).toHaveCount(0);

  await bar().getByRole('button', { name: 'Browser window' }).click();
  await expect(page.locator('html')).toHaveClass(/player-window-open/);
  await expect(bar().getByRole('button', { name: 'Browser window' })).toHaveAttribute('aria-pressed', 'true');
  await expect(pageCard).toHaveCount(0);
  await expect(seasonButton).toHaveAttribute('aria-expanded', 'false');
  await seasonButton.click();
  const list = overlay('Season');
  await expect(list).toBeVisible();
  await expect(seasonButton).toHaveAttribute('aria-expanded', 'true');
  await expect(titlesOf(list)).toHaveText([entryText(1, first.title), entryText(2, second.title), entryText(3, third.title)]);
  await expect(current(list)).toHaveCount(1);
  await expect(current(list)).toContainText(second.title);
  // The page-view stage left the list 0 px high; the window view must give it room.
  expect(await list.locator('.player-queue-list').evaluate((e) => e.clientHeight)).toBeGreaterThan(100);
  await expectNoAxeViolations(page);

  await list.getByRole('button', { name: 'Close list' }).click();
  await expect(list).toHaveCount(0);
  await seasonButton.click();
  await list.getByRole('link', { name: third.title }).click();

  await expect(page).toHaveURL(new RegExp(`/play/${third.id}$`));
  await expect(page.getByRole('heading', { name: `Playing ${third.title}` })).toBeAttached();
  await expect(page.locator('html')).toHaveClass(/player-window-open/);
  await expect(page.locator('.player-stage')).toHaveClass(/player-stage--window/);
  await expect(list).toHaveCount(0);
  await seasonButton.click();
  await expect(current(list)).toContainText(third.title);

  // Esc closes the overlay first, the second Esc leaves the window view.
  await page.keyboard.press('Escape');
  await expect(list).toHaveCount(0);
  await expect(page.locator('html')).toHaveClass(/player-window-open/);
  await page.keyboard.press('Escape');
  await expect(page.locator('html')).not.toHaveClass(/player-window-open/);
  await expect(card('Season')).toBeVisible();
});

test('playlist queue: entries in playlist order, picking one from the card keeps ?playlist=', async () => {
  const [first] = episodes as [Card];
  const created = await api.post('api/v1/playlists', { headers: { authorization }, data: { name: 'Queue E2E', itemIds: [movie.id, first.id] } });
  expect(created.status(), await created.text()).toBe(201);
  playlistId = ((await created.json()) as { id: string }).id;

  await open(`play/${movie.id}?playlist=${playlistId}`);
  const pageCard = card('Playlist');
  await expect(titlesOf(pageCard)).toHaveText([entryText(1, movie.title), entryText(2, first.title)]);
  await expect(current(pageCard)).toContainText(movie.title);

  await pageCard.getByRole('link', { name: first.title }).click();
  await expect(page).toHaveURL(new RegExp(`/play/${first.id}\\?playlist=${playlistId}$`));
  await expect(page.getByRole('heading', { name: `Playing ${first.title}` })).toBeVisible();
  await expect(current(card('Playlist'))).toContainText(first.title);
  await expect(bar().getByRole('button', { name: 'Season', exact: true })).toHaveCount(0);

  await bar().getByRole('button', { name: 'Browser window' }).click();
  await bar().getByRole('button', { name: 'Playlist', exact: true }).click();
  const list = overlay('Playlist');
  await expect(titlesOf(list)).toHaveText([entryText(1, movie.title), entryText(2, first.title)]);
  await expect(current(list)).toContainText(first.title);
  await expect(list.getByRole('link', { name: movie.title })).toHaveAttribute('href', new RegExp(`/play/${movie.id}\\?playlist=${playlistId}$`));
  await expectNoAxeViolations(page);
  await page.keyboard.press('Escape');
  await page.keyboard.press('Escape');
  await expect(page.locator('html')).not.toHaveClass(/player-window-open/);
});

test('a movie without playlist has no queue button and no card', async () => {
  await open(`play/${movie.id}`);
  await expect(bar().getByRole('button', { name: 'In page' })).toBeVisible();
  await expect(bar().getByRole('button', { name: /^(Season|Playlist)$/ })).toHaveCount(0);
  await expect(bar().locator('[aria-controls$="-queue"], [aria-controls$="-queue-card"]')).toHaveCount(0);
  await expect(page.locator('aside.player-queue-card')).toHaveCount(0);
  await expectNoAxeViolations(page);
});
