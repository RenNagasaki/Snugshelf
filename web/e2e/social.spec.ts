import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import { admin, createUser, expectNoAxeViolations, signIn, signInForToken } from './helpers';

/**
 * Reviews and recommendations (D155 (f)(g), Feedback I T10): the admin reviews a movie on the shelf and recommends it
 * to a new user with a note; the user finds it under "Recommended for you", sees the review, writes and deletes an own
 * review and dismisses the recommendation. Needs a movie with a TMDB id: admin.spec.ts matches the unknown film to
 * tmdb 603. Runs in `<run>-items` after the first-time setup and deletes its review at the end.
 */
test.describe.configure({ mode: 'serial' });

const reader = { name: 'rita', password: 'rita password 1' };
const note = 'Watch it on a big screen.';
const reviewText = 'Slow start, great ending.';

let adminContext: BrowserContext | undefined;
let readerContext: BrowserContext | undefined;
let adminPage: Page;
let readerPage: Page;
let movie = { id: '', title: '', libraryId: '' };

const inItemsProject = () => test.info().project.name.endsWith('-items');

test.beforeEach(() => {
  test.skip(!inItemsProject(), 'needs the admin of the first-time setup and the match of admin.spec.ts (project <run>-items)');
});

test.beforeAll(async ({ browser }) => {
  if (!inItemsProject()) return;
  test.setTimeout(240_000);
  adminContext = await browser.newContext({ locale: 'en-US' });
  adminPage = await adminContext.newPage();
  const authorization = await signInForToken(adminPage, admin.name, admin.password);
  const api = adminPage.request;
  const list = await api.get('api/v1/items?kind=movie', { headers: { authorization } });
  expect(list.ok(), await list.text()).toBe(true);
  const ids = ((await list.json()) as { items: { id: string }[] }).items.map((i) => i.id);
  for (const id of ids) {
    const view = (await (await api.get(`api/v1/items/${id}`, { headers: { authorization } })).json()) as { title: string; libraryId: string; externalIds: Partial<Record<string, string>> };
    if (view.externalIds.tmdb !== undefined) {
      movie = { id, title: view.title, libraryId: view.libraryId };
      break;
    }
  }
  expect(movie.id, 'a movie with a TMDB id').not.toBe('');
  await createUser(api, authorization, reader.name, reader.password, 'user', [movie.libraryId]);
  readerContext = await browser.newContext({ locale: 'en-US' });
  readerPage = await readerContext.newPage();
  await signIn(readerPage, reader.name, reader.password);
});

test.afterAll(async () => {
  await readerContext?.close();
  await adminContext?.close();
});

test('the admin reviews the movie and recommends it with a note', async () => {
  await adminPage.goto(`item/${movie.id}`);
  const reviews = adminPage.getByRole('region', { name: 'Reviews' });
  await expect(reviews.getByText('No reviews yet.')).toBeVisible();
  await reviews.getByRole('button', { name: 'Write a review' }).click();
  await reviews.getByLabel('Your review').fill(`  ${reviewText}  `);
  await reviews.getByRole('button', { name: 'Save' }).click();
  await expect(reviews.getByText(reviewText)).toBeVisible();
  await expect(reviews.getByRole('button', { name: 'Edit your review' })).toBeVisible();
  await expectNoAxeViolations(adminPage);

  await adminPage.getByRole('button', { name: 'Recommend', exact: true }).click();
  const dialog = adminPage.getByRole('dialog', { name: `Recommend ${movie.title}` });
  await dialog.getByRole('checkbox', { name: reader.name }).check();
  await dialog.getByLabel('Note (optional)').fill(note);
  await expectNoAxeViolations(adminPage);
  await dialog.getByRole('button', { name: 'Send recommendation' }).click();
  await expect(dialog.getByRole('status')).toHaveText(`Sent to ${reader.name}.`);
  await expect(dialog.getByRole('checkbox', { name: reader.name })).toBeDisabled();
  await dialog.getByRole('button', { name: 'Close' }).click();
  await expect(dialog).toBeHidden();
});

test('the recipient sees the recommendation and the review, writes and deletes an own review', async () => {
  await readerPage.goto('');
  const block = readerPage.getByRole('region', { name: 'Recommended for you' });
  await expect(block.getByRole('link', { name: movie.title })).toBeVisible();
  await expect(block.getByText(`From ${admin.name}`)).toBeVisible();
  await expect(block.getByText(note)).toBeVisible();
  await expectNoAxeViolations(readerPage);

  await block.getByRole('link', { name: movie.title }).click();
  const reviews = readerPage.getByRole('region', { name: 'Reviews' });
  await expect(reviews.getByText(reviewText)).toBeVisible();
  await expect(reviews.getByRole('button', { name: /Delete review by/ })).toHaveCount(0);
  await reviews.getByRole('button', { name: 'Write a review' }).click();
  await reviews.getByLabel('Your review').fill('Mine.');
  await reviews.getByRole('button', { name: 'Save' }).click();
  await expect(reviews.getByRole('listitem')).toHaveCount(2);
  await reviews.getByRole('button', { name: 'Delete your review' }).click();
  await reviews.getByRole('button', { name: 'Yes, delete' }).click();
  await expect(reviews.getByText('Mine.')).toBeHidden();
  await expect(reviews.getByRole('listitem')).toHaveCount(1);
});

test('dismissing hides the recommendation for good', async () => {
  await readerPage.goto('');
  const block = readerPage.getByRole('region', { name: 'Recommended for you' });
  await block.getByRole('button', { name: `Hide recommendation of ${movie.title}` }).click();
  await expect(block).toBeHidden();
  const loaded = readerPage.waitForResponse((r) => r.url().endsWith('/api/v1/recommendations') && r.request().method() === 'GET');
  await readerPage.reload();
  expect(await (await loaded).json()).toEqual([]);
  await expect(readerPage.getByRole('region', { name: 'Recommended for you' })).toHaveCount(0);

  await adminPage.goto(`item/${movie.id}`);
  const reviews = adminPage.getByRole('region', { name: 'Reviews' });
  await reviews.getByRole('button', { name: 'Delete your review' }).click();
  await reviews.getByRole('button', { name: 'Yes, delete' }).click();
  await expect(reviews.getByText('No reviews yet.')).toBeVisible();
});
