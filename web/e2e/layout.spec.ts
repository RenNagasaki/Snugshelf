import { expect, test, type BrowserContext, type Locator, type Page } from '@playwright/test';
import { admin, signInForToken } from './helpers';

/**
 * Feedback J scope 11: a modal dialog locks the page scroll, the detail page play buttons ("From start" of scope 9,
 * play target stubbed to resume) keep a line of their own and the actions below share one centre line and do not move
 * with the resume state, the integration card
 * footer keeps its distance. Uses "Big Buck Bunny" of the `<run>-items` data and an own
 * Sonarr instance created through the API (removed in `afterAll`).
 */
test.describe.configure({ mode: 'serial' });

let context: BrowserContext | undefined;
let page: Page;
let authorization = '';
let movieId = '';
let instanceId = '';

const inItemsProject = () => test.info().project.name.endsWith('-items');
const instanceName = () => `Layout Sonarr ${test.info().project.name}`;

test.beforeEach(() => {
  test.skip(!inItemsProject(), 'needs the data of admin.spec.ts (project <run>-items)');
});

test.beforeAll(async ({ browser }) => {
  if (!inItemsProject()) return;
  test.setTimeout(150_000);
  context = await browser.newContext({ locale: 'en-US', viewport: { width: 1280, height: 480 } });
  page = await context.newPage();
  authorization = await signInForToken(page, admin.name, admin.password);
  const movies = await page.request.get('api/v1/items?kind=movie', { headers: { authorization } });
  expect(movies.ok()).toBe(true);
  const movie = ((await movies.json()) as { items: { id: string; title: string }[] }).items.find((i) => i.title === 'Big Buck Bunny');
  expect(movie, 'Big Buck Bunny missing from GET /items').toBeDefined();
  movieId = movie?.id ?? '';
  const created = await page.request.post('api/v1/integrations/arr', {
    headers: { authorization },
    data: { kind: 'sonarr', name: instanceName(), baseUrl: 'http://127.0.0.1:9', apiKey: 'layout-api-key', pathMappings: [], removeEntryAfterDelete: false },
  });
  expect(created.status(), `POST arr instance: ${String(created.status())}`).toBe(201);
  instanceId = ((await created.json()) as { instance: { id: string } }).instance.id;
});

test.afterAll(async () => {
  if (instanceId !== '') {
    const removed = await page.request.delete(`api/v1/integrations/arr/${instanceId}`, { headers: { authorization } });
    expect(removed.ok(), `DELETE arr instance: ${String(removed.status())}`).toBe(true);
  }
  await context?.close();
});

const scrollY = () => page.evaluate(() => window.scrollY);

/** Resolves once the window saw a wheel event and two frames passed after it, the time a wheel scroll starts in. */
async function wheelAt(x: number, y: number, deltaY: number) {
  const seen = page.evaluate(
    () =>
      new Promise<void>((resolve) => {
        window.addEventListener(
          'wheel',
          () => {
            requestAnimationFrame(() => {
              requestAnimationFrame(() => {
                resolve();
              });
            });
          },
          { once: true, capture: true },
        );
      }),
  );
  await page.mouse.move(x, y);
  await page.mouse.wheel(0, deltaY);
  await seen;
}

/** Vertical centres of the visible buttons and links in `row`, each with its accessible name or text. */
async function centres(row: Locator): Promise<{ name: string; icon: boolean; centre: number }[]> {
  return row.evaluate((element) =>
    [...element.querySelectorAll<HTMLElement>('button, a')]
      .filter((b) => b.closest('dialog') === null && b.checkVisibility({ visibilityProperty: true }))
      .map((b) => {
        const box = b.getBoundingClientRect();
        return { name: b.getAttribute('aria-label') ?? b.textContent, icon: b.classList.contains('icon-button'), centre: box.top + box.height / 2 };
      }),
  );
}

function expectOneCentreLine(found: { name: string | null; icon: boolean; centre: number }[], needsText = true) {
  expect(found.some((b) => b.icon), JSON.stringify(found)).toBe(true);
  if (needsText) expect(found.some((b) => !b.icon), JSON.stringify(found)).toBe(true);
  const lines = found.map((b) => b.centre);
  expect(Math.max(...lines) - Math.min(...lines), JSON.stringify(found)).toBeLessThanOrEqual(1);
}

test('the page does not scroll under the open item editor', async () => {
  await page.goto(`item/${movieId}`);
  const open = page.getByRole('button', { name: 'Edit metadata' });
  await expect(open).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollHeight > window.innerHeight)).toBe(true);

  await wheelAt(640, 240, 300);
  await expect.poll(scrollY).toBeGreaterThan(0);
  await page.evaluate(() => {
    window.scrollTo(0, 0);
  });
  await expect.poll(scrollY).toBe(0);

  await open.click();
  const dialog = page.getByRole('dialog', { name: /^Edit metadata: / });
  await expect(dialog).toBeVisible();
  const box = await dialog.boundingBox();
  expect(box).not.toBeNull();
  const backdropX = Math.max(1, (box?.x ?? 0) / 2);
  expect(backdropX).toBeLessThan(box?.x ?? 0);

  const before = await scrollY();
  await wheelAt(backdropX, 240, 300);
  expect(await scrollY()).toBe(before);
  await expect(page.locator('html')).toHaveCSS('overflow-y', 'hidden');

  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(dialog).toHaveCount(0);
  await expect(page.locator('html')).not.toHaveClass(/modal-open/);
  await wheelAt(640, 240, 300);
  await expect.poll(scrollY).toBeGreaterThan(0);
});

/** The play line of the detail actions and every other visible control of the row with its centre. */
async function actionLines(row: Locator) {
  return row.evaluate((element) => {
    const play = element.querySelector<HTMLElement>('.play-actions');
    const box = play?.getBoundingClientRect();
    const describe = (b: HTMLElement) => {
      const r = b.getBoundingClientRect();
      return { name: b.getAttribute('aria-label') ?? b.textContent, icon: b.classList.contains('icon-button'), centre: r.top + r.height / 2, top: r.top, height: r.height };
    };
    const visible = [...element.querySelectorAll<HTMLElement>('button, a')]
      .filter((b) => b.closest('dialog') === null && b.checkVisibility({ visibilityProperty: true }));
    return {
      playBottom: box?.bottom ?? Number.NaN,
      play: visible.filter((b) => play?.contains(b) === true).map(describe),
      rest: visible.filter((b) => play?.contains(b) !== true).map(describe),
    };
  });
}

test('the play buttons keep a line of their own: the actions below sit the same with and without "From start"', async () => {
  await page.setViewportSize({ width: 1600, height: 900 });
  const row = page.locator('.item-main > .actions');
  await page.goto(`item/${movieId}`);
  await expect(row.getByRole('link', { name: 'Play', exact: true })).toBeVisible();
  await expect(row.getByRole('button', { name: 'Edit metadata' })).toBeVisible();
  const plain = await actionLines(row);

  await page.route(`**/api/v1/items/${movieId}/play-target`, (route) =>
    route.fulfill({
      contentType: 'application/json',
      body: JSON.stringify({ itemId: movieId, seasonId: null, seasonNumber: null, episodeNumber: null, resume: true, positionTicks: 6_000_000_000, runtimeSeconds: 1200, openSeasonId: null }),
    }),
  );
  try {
    await page.goto(`item/${movieId}`);
    await expect(row.getByRole('link', { name: 'Resume', exact: true })).toBeVisible();
    await expect(row.getByRole('link', { name: 'From start', exact: true })).toBeVisible();
    await expect(row.getByRole('button', { name: 'Edit metadata' })).toBeVisible();
    const resumed = await actionLines(row);

    expect(plain.play.map((b) => b.name)).toEqual(['Play']);
    expect(resumed.play.map((b) => [b.name, b.height])).toEqual([['Resume', 44], ['From start', 44]]);
    expect(Math.abs((resumed.play[0]?.centre ?? 0) - (resumed.play[1]?.centre ?? Number.NaN))).toBeLessThanOrEqual(1);
    for (const layout of [plain, resumed]) {
      expect(Math.min(...layout.rest.map((b) => b.top)), JSON.stringify(layout)).toBeGreaterThanOrEqual(layout.playBottom);
      expectOneCentreLine(layout.rest, false);
    }
    expect(resumed.rest.map((b) => [b.name, b.centre])).toEqual(plain.rest.map((b) => [b.name, b.centre]));
  } finally {
    await page.unroute(`**/api/v1/items/${movieId}/play-target`);
  }
});

test('integration card: one centre line in the footer and at least 16 px above it', async () => {
  await page.goto('admin/integrations');
  const card = page.getByRole('article', { name: instanceName(), exact: true });
  await expect(card).toBeVisible();
  const footer = card.locator('> .actions');
  await expect(footer.getByRole('button', { name: `Edit: ${instanceName()}` })).toBeVisible();
  expectOneCentreLine(await centres(footer));

  const gap = await footer.evaluate((element) => {
    const above = element.previousElementSibling;
    if (above === null) return -1;
    return element.getBoundingClientRect().top - above.getBoundingClientRect().bottom;
  });
  expect(gap).toBeGreaterThanOrEqual(16);
});
