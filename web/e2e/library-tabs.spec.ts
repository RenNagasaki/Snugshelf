import { expect, test, type APIRequestContext, type BrowserContext, type Page } from '@playwright/test';
import { addScannedLibrary, admin, apiSignInAdmin, expectNoAxeViolations, openLibrary, removeLibrary, signIn } from './helpers';

/**
 * Library tabs (Feedback I, D155): Start, Stoebern, Regal, Kollektionen and Genres of a movie and a show library, each
 * tab reached through the tab bar, its URL and axe. Media from e2e/fixtures/media/browse under E2E_MEDIA_PATH (two
 * movies of 1987 and 2001, one show with two episodes). Without TMDB the Stoebern grid shows the provider error; the
 * lists of the area are what this spec checks there.
 */
test.describe.configure({ mode: 'serial' });

const movies = 'Tabs Movies';
const shows = 'Tabs Shows';
const media = `${process.env.E2E_MEDIA_PATH ?? ''}/browse`;

// Needs the admin of onboarding.spec.ts and the browse fixture folders free; outside `<run>-library-tabs` it skips itself.
const afterOnboarding = () => test.info().project.name.endsWith('-library-tabs');

let api: APIRequestContext;
let authorization = '';
let context: BrowserContext;
let page: Page;
const ids: Record<string, string> = {};

test.beforeEach(() => {
  test.skip(!afterOnboarding(), 'needs the admin of onboarding.spec.ts (project <run>-library-tabs)');
});

test.beforeAll(async ({ browser, playwright, baseURL }) => {
  if (!afterOnboarding()) return;
  test.setTimeout(240_000);
  expect(process.env.E2E_MEDIA_PATH, 'E2E_MEDIA_PATH missing').toBeDefined();
  api = await playwright.request.newContext({ baseURL });
  authorization = await apiSignInAdmin(api);
  ids[movies] = await addScannedLibrary(api, authorization, movies, 'movies', `${media}/movies`);
  ids[shows] = await addScannedLibrary(api, authorization, shows, 'shows', `${media}/shows`);
  // The sidebar lists the libraries loaded at sign-in, so the browser signs in after they exist.
  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  await signIn(page, admin.name, admin.password);
});

test.afterAll(async () => {
  if (!afterOnboarding()) return;
  await context.close();
  for (const id of Object.values(ids)) await removeLibrary(api, authorization, id);
  await api.dispose();
});

async function openTab(name: string, tab: string, path: string) {
  await page.getByRole('navigation', { name: `Sections of ${name}` }).getByRole('link', { name: tab, exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/library/${ids[name] ?? ''}${path}$`));
  await expect(page.getByRole('navigation', { name: `Sections of ${name}` }).getByRole('link', { name: tab, exact: true })).toHaveAttribute('aria-current', 'page');
}

test('Movie library: Start, Browse, Shelf, Collections and Genres', async () => {
  await openLibrary(page, movies);
  await expect(page).toHaveURL(new RegExp(`/library/${ids[movies] ?? ''}$`));
  await expect(page.getByRole('heading', { name: movies, level: 2 })).toBeVisible();
  const unwatched = page.getByRole('region', { name: 'Unwatched' });
  await expect(unwatched.getByRole('link', { name: /^Alpha Browse/ })).toBeVisible();
  await expect(unwatched.getByRole('link', { name: /^Beta Browse/ })).toBeVisible();
  await expect(page.getByRole('region', { name: 'Next up' })).toHaveCount(0);
  await expect(page.getByRole('region', { name: 'To-watch shelf' })).toHaveCount(0);
  await expectNoAxeViolations(page);

  await openTab(movies, 'Browse', '/browse');
  await expect(page.getByRole('group', { name: 'List' }).getByRole('button')).toHaveText(['Trending', 'Popular', 'Top rated', 'In cinemas', 'Coming soon']);
  await expectNoAxeViolations(page);

  await openTab(movies, 'Shelf', '/shelf');
  const grid = page.getByRole('list', { name: `Items in ${movies}` });
  await expect(grid.getByRole('link', { name: /^Alpha Browse/ })).toBeVisible();
  await expect(grid.getByRole('link', { name: /^Beta Browse/ })).toBeVisible();
  await expectNoAxeViolations(page);

  await openTab(movies, 'Collections', '/collections');
  await expect(page.getByRole('region', { name: 'Collections' })).toBeVisible();
  await expectNoAxeViolations(page);

  await openTab(movies, 'Genres', '/genres');
  await expect(page.getByText('No genres in this library yet.')).toBeVisible();
  const decades = page.getByRole('region', { name: 'Decades' }).getByRole('link');
  await expect(decades).toHaveText(['1980s1 title', '2000s1 title']);
  await expectNoAxeViolations(page);
  await decades.first().click();
  await expect(page).toHaveURL(new RegExp(`/library/${ids[movies] ?? ''}/shelf\\?yearFrom=1980&yearTo=1989$`));
  await expect(grid.getByRole('link', { name: /^Beta Browse/ })).toBeVisible();
  await expect(grid.getByRole('link', { name: /^Alpha Browse/ })).toHaveCount(0);

  await page.getByRole('navigation', { name: `Sections of ${movies}` }).getByRole('link', { name: 'Shelf', exact: true }).focus();
  await page.keyboard.press('ArrowLeft');
  await expect(page.getByRole('navigation', { name: `Sections of ${movies}` }).getByRole('link', { name: 'Browse', exact: true })).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page).toHaveURL(new RegExp(`/library/${ids[movies] ?? ''}/browse$`));
});

test('Show library: next up on Start and the show lists on Browse', async () => {
  const library = ids[shows] ?? '';
  const items = await api.get(`api/v1/items?libraryId=${library}&kind=episode&limit=10`, { headers: { authorization } });
  const pilot = ((await items.json()) as { items: { id: string; title: string }[] }).items.find((i) => i.title === 'Pilot');
  expect(pilot, 'Pilot episode').toBeDefined();
  const watched = await api.put(`api/v1/items/${pilot?.id ?? ''}/state`, { headers: { authorization }, data: { watched: true } });
  expect(watched.status(), await watched.text()).toBe(200);

  await openLibrary(page, shows);
  await expect(page.getByRole('region', { name: 'Next up' }).getByRole('link', { name: /^Second Gamma Browse/ })).toBeVisible();
  await expect(page.getByRole('region', { name: 'Unwatched' }).getByRole('link', { name: /^Gamma Browse/ })).toBeVisible();
  await expectNoAxeViolations(page);

  await openTab(shows, 'Browse', '/browse');
  await expect(page.getByRole('group', { name: 'List' }).getByRole('button')).toHaveText(['Trending', 'Popular', 'Top rated', 'On the air', 'Airing today', 'New soon']);
  await page.getByRole('group', { name: 'List' }).getByRole('button', { name: 'Airing today' }).click();
  await expect(page.getByRole('group', { name: 'List' }).getByRole('button', { name: 'Airing today' })).toHaveAttribute('aria-pressed', 'true');
  await expectNoAxeViolations(page);

  await openTab(shows, 'Shelf', '/shelf');
  await expect(page.getByRole('list', { name: `Items in ${shows}` }).getByRole('link', { name: /^Gamma Browse/ })).toBeVisible();
  await openTab(shows, 'Genres', '/genres');
  await expect(page.getByRole('region', { name: 'Decades' }).getByRole('link')).toHaveText(['2010s1 title']);
});
