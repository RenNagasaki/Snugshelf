import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import { admin, expectNoAxeViolations, signIn } from './helpers';

/**
 * Discover detail page, trailer carousel (feedback H): one large trailer at a time. The details answer is mocked (two
 * trailers, no images, so no TMDB is needed) and embedding is switched off only in the mocked presentation answer, so
 * nothing loads from YouTube and the shared server setting stays untouched. Needs the admin of the initial setup,
 * so it runs in `<run>-items`.
 */
test.describe.configure({ mode: 'serial' });

let context: BrowserContext | undefined;
let page: Page;

const inItemsProject = () => test.info().project.name.endsWith('-items');

const details = {
  kind: 'movie',
  tmdbId: '603',
  title: 'Trailer Probe',
  originalTitle: null,
  year: 1999,
  tagline: null,
  overview: 'A title with two trailers.',
  genres: ['Action'],
  runtimeMinutes: 136,
  contentRating: null,
  ageRating: null,
  rating: null,
  voteCount: 0,
  posterUrl: null,
  backdropUrl: null,
  gallery: [],
  trailers: [
    { key: 'trailer-one', name: 'Official Trailer', type: 'Trailer', language: 'en' },
    { key: 'trailer-two', name: 'Teaser', type: 'Teaser', language: 'en' },
  ],
  cast: [],
  crew: [],
  itemId: null,
  watchlist: false,
  availability: { standard: { state: 'none' }, uhd: { state: 'none' } },
};

test.beforeEach(() => {
  test.skip(!inItemsProject(), 'needs the admin of the initial setup (project <run>-items)');
});

test.beforeAll(async ({ browser }) => {
  if (!inItemsProject()) return;
  context = await browser.newContext({ locale: 'en-US', viewport: { width: 1440, height: 900 } });
  page = await context.newPage();
  await page.route('**/api/v1/discover/movie/*/details', async (route) => {
    await route.fulfill({ json: details });
  });
  await page.route('**/api/v1/playback/presentation', async (route) => {
    const response = await route.fetch();
    await route.fulfill({ response, json: { ...((await response.json()) as object), trailerEmbedEnabled: false } });
  });
  await signIn(page, admin.name, admin.password);
});

test.afterAll(async () => {
  await context?.close();
});

type Measure = { readonly slide: number; readonly content: number; readonly scroll: number };

async function measure(): Promise<Measure> {
  return page.evaluate(() => {
    const slide = document.querySelector('.trailer-slide.is-current');
    const article = document.querySelector('.discover-detail');
    if (slide === null || article === null) throw new Error('trailer slide or article missing');
    const style = getComputedStyle(article);
    const content = article.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight);
    return { slide: slide.getBoundingClientRect().width, content, scroll: document.documentElement.scrollWidth };
  });
}

const position = () => page.locator('.trailer-position');

test('shows one large trailer at a time and pages to the second', async () => {
  await page.goto('discover/movie/603');
  await expect(page.getByRole('heading', { level: 2, name: 'Trailer Probe' })).toBeVisible();
  await expect(position()).toHaveText('1 of 2');
  await expect(page.getByRole('button', { name: 'Previous trailer' })).toBeDisabled();
  await expect(page.getByRole('link', { name: 'Watch Official Trailer (Trailer) on YouTube' })).toBeVisible();
  expect(await page.locator('iframe').count()).toBe(0);

  const wide = await measure();
  test.info().annotations.push({ type: 'slide width 1440', description: `${String(wide.slide)} px of ${String(wide.content)} px content` });
  expect(wide.slide).toBeGreaterThanOrEqual(704);
  await expectNoAxeViolations(page);

  await page.getByRole('button', { name: 'Next trailer' }).click();
  await expect(position()).toHaveText('2 of 2');
  await expect(page.getByRole('button', { name: 'Next trailer' })).toBeDisabled();
  await expect(page.getByRole('link', { name: 'Watch Teaser (Teaser) on YouTube' })).toBeInViewport();
});

test('spans the content width at 390 px without horizontal page scroll', async () => {
  await page.setViewportSize({ width: 390, height: 844 });
  await page.goto('discover/movie/603');
  await expect(position()).toHaveText('1 of 2');
  const narrow = await measure();
  test.info().annotations.push({ type: 'slide width 390', description: `${String(narrow.slide)} px of ${String(narrow.content)} px content` });
  expect(Math.abs(narrow.slide - narrow.content)).toBeLessThanOrEqual(1);
  expect(narrow.scroll).toBeLessThanOrEqual(390);

  await page.getByRole('button', { name: 'Next trailer' }).click();
  await expect(position()).toHaveText('2 of 2');
});
