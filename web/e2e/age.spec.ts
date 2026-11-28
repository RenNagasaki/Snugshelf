import { expect, test, type APIRequestContext, type BrowserContext, type Page } from '@playwright/test';
import { admin, expectNoAxeViolations, signInForToken, submitPastRateLimit, waitForJob, withBearer } from './helpers';

/**
 * Ausstiegskriterium M2: Ein User mit `MaxAge` sieht in Suche, Hubs und Bildern nichts über seiner Altersgrenze.
 * Eigene Bibliothek aus e2e/fixtures/media/age (Freigaben PG, PG-13 und R per NFO `mpaa`, Land US, je ein Poster),
 * ein eingeladener User mit `maxAge` 12 und Zugriff nur auf sie. Danach hebt der Admin „Teen Age“ per PATCH auf R:
 * der Film verschwindet aus Hub und Suche, eine vorher signierte Poster-URL gibt 404 (Sicht bei jedem Abruf, D66
 * Punkt 7). Läuft in den Projekten `<lauf>-items` (nach admin.spec.ts, vor browse.spec.ts) und löscht am Ende ihre
 * Bibliothek.
 */
test.describe.configure({ mode: 'serial' });

const library = 'Age Movies';
const carol = { name: 'carol', password: 'carol password 1' };
const media = `${process.env.E2E_MEDIA_PATH ?? ''}/age/movies`;
// Die Startseite führt „Zuletzt hinzugefügt“ aller Bibliotheken in „Fresh on the shelf“ zusammen (D116).
const hub = 'Fresh on the shelf';

type Card = { id: string; title: string; poster: { id: string; url: string } | null };

let adminContext: BrowserContext | undefined;
let userContext: BrowserContext | undefined;
let adminPage: Page;
let userPage: Page;
let adminAuth = '';
let userAuth = '';
let libraryId = '';
const ids = new Map<string, string>();

const inItemsProject = () => test.info().project.name.endsWith('-items');

test.beforeEach(() => {
  test.skip(!inItemsProject(), 'braucht den Admin aus admin.spec.ts (Projekt <lauf>-items)');
});

async function cards(api: APIRequestContext, authorization: string): Promise<Card[]> {
  const response = await api.get(`api/v1/items?libraryId=${libraryId}&kind=movie`, { headers: { authorization } });
  expect(response.ok(), await response.text()).toBe(true);
  return ((await response.json()) as { items: Card[] }).items;
}

test.beforeAll(async ({ browser }) => {
  if (!inItemsProject()) return;
  test.setTimeout(240_000);
  expect(process.env.E2E_MEDIA_PATH, 'E2E_MEDIA_PATH fehlt').toBeDefined();
  adminContext = await browser.newContext({ locale: 'en-US' });
  adminPage = await adminContext.newPage();
  // Eine Anmeldung je Rolle (Limit `auth`): der Admin über die WebUI, der User beim Einlösen der Einladung.
  adminAuth = await signInForToken(adminPage, admin.name, admin.password);
  const api = adminPage.request;
  const headers = { authorization: adminAuth };

  const created = await api.post('api/v1/libraries', { headers, data: { name: library, type: 'movies', folders: [media] } });
  expect(created.status(), await created.text()).toBe(201);
  libraryId = ((await created.json()) as { id: string }).id;
  const scan = await api.post(`api/v1/libraries/${libraryId}/scan`, { headers, data: null });
  await waitForJob(api, adminAuth, ((await scan.json()) as { jobId: string }).jobId);
  // Der Refresh (NFO, Poster) läuft nach dem Scan als eigener Job: warten, bis alle drei Poster und Freigaben da sind.
  await expect
    .poll(async () => (await cards(api, adminAuth)).filter((c) => c.poster !== null).length, { timeout: 60_000 })
    .toBe(3);
  for (const card of await cards(api, adminAuth)) ids.set(card.title, card.id);
  for (const [title, age] of [
    ['Kids Age', 6],
    ['Teen Age', 12],
    ['Adult Age', 18],
  ] as const) {
    const view = (await (await api.get(`api/v1/items/${ids.get(title) ?? ''}`, { headers })).json()) as { effectiveAgeRating: number | null };
    expect(view.effectiveAgeRating, title).toBe(age);
  }

  const invite = await api.post('api/v1/users/invite', { headers, data: { role: 'user', isGuest: false, maxAge: 12, libraryIds: [libraryId] } });
  expect(invite.status(), await invite.text()).toBe(201);
  const code = ((await invite.json()) as { code: string }).code;

  userContext = await browser.newContext({ locale: 'en-US' });
  userPage = await userContext.newPage();
  await userPage.goto(`#/invite?code=${encodeURIComponent(code)}`);
  await userPage.getByLabel('User name').fill(carol.name);
  await userPage.getByLabel('New password').fill(carol.password);
  await userPage.getByLabel('Repeat password').fill(carol.password);
  userAuth = await withBearer(userPage, () =>
    submitPastRateLimit(userPage.getByRole('button', { name: 'Create account' }), userPage.getByRole('heading', { name: `Welcome, ${carol.name}` })),
  );
});

test.afterAll(async () => {
  if (libraryId !== '' && adminContext !== undefined) {
    const api = adminPage.request;
    const response = await api.delete(`api/v1/libraries/${libraryId}`, { headers: { authorization: adminAuth } });
    if (response.status() === 202) await waitForJob(api, adminAuth, ((await response.json()) as { jobId: string }).jobId);
  }
  await userContext?.close();
  await adminContext?.close();
});

test('User mit MaxAge 12: Hub, Raster und Suche zeigen nichts über 12, Bild und Detail des R-Films nicht', async () => {
  await userPage.getByRole('link', { name: 'Home' }).click();
  const recent = userPage.getByRole('region', { name: hub });
  await expect(recent.getByRole('article', { name: 'Kids Age' })).toBeVisible();
  await expect(recent.getByRole('article', { name: 'Teen Age' })).toBeVisible();
  await expect(recent.getByRole('article', { name: 'Adult Age' })).toHaveCount(0);
  await expectNoAxeViolations(userPage);

  await userPage.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: library }).click();
  await expect(userPage.getByRole('status').filter({ hasText: '2 items' })).toBeVisible();
  await expect(userPage.getByRole('list', { name: `Items in ${library}` }).getByRole('link', { name: /^Adult Age/ })).toHaveCount(0);

  await userPage.goto('search?q=age');
  const results = userPage.getByRole('list', { name: 'Movies and shows' });
  await expect(results.getByRole('article', { name: 'Kids Age' })).toBeVisible();
  await expect(results.getByRole('article', { name: 'Teen Age' })).toBeVisible();
  await expect(results.getByRole('article', { name: 'Adult Age' })).toHaveCount(0);
  await expectNoAxeViolations(userPage);

  // Wie eine App: Detail 404, signieren lässt das Poster des R-Films aus, der Admin sieht es.
  const api = userPage.request;
  const adult = ids.get('Adult Age') ?? '';
  expect((await api.get(`api/v1/items/${adult}`, { headers: { authorization: userAuth } })).status()).toBe(404);
  const adultView = (await (await adminPage.request.get(`api/v1/items/${adult}`, { headers: { authorization: adminAuth } })).json()) as {
    images: { id: string }[];
  };
  const adultImage = adultView.images[0]?.id ?? '';
  expect(adultImage).not.toBe('');
  const signed = await api.post('api/v1/images/sign', { headers: { authorization: userAuth }, data: { imageIds: [adultImage] } });
  expect(signed.ok(), await signed.text()).toBe(true);
  expect(JSON.stringify(await signed.json())).not.toContain(adultImage);
  await userPage.goto(`item/${adult}`);
  await expect(userPage.getByRole('alert')).toBeVisible();
  await expect(userPage.getByRole('heading', { name: 'Adult Age' })).toHaveCount(0);
});

test('Admin hebt „Teen Age“ auf R: Hub, Suche und Poster-URL des Users folgen sofort', async () => {
  const teen = (await cards(userPage.request, userAuth)).find((c) => c.title === 'Teen Age');
  const posterUrl = teen?.poster?.url ?? '';
  expect(posterUrl).not.toBe('');
  expect((await userPage.request.get(posterUrl)).status()).toBe(200);

  const patch = await adminPage.request.patch(`api/v1/items/${ids.get('Teen Age') ?? ''}`, {
    headers: { authorization: adminAuth },
    data: { contentRating: 'R' },
  });
  expect(patch.ok(), await patch.text()).toBe(true);

  expect((await userPage.request.get(posterUrl)).status()).toBe(404);
  await userPage.goto('');
  const recent = userPage.getByRole('region', { name: hub });
  await expect(recent.getByRole('article', { name: 'Kids Age' })).toBeVisible();
  await expect(recent.getByRole('article', { name: 'Teen Age' })).toHaveCount(0);
  await userPage.goto('search?q=age');
  const results = userPage.getByRole('list', { name: 'Movies and shows' });
  await expect(results.getByRole('article', { name: 'Kids Age' })).toBeVisible();
  await expect(results.getByRole('article', { name: 'Teen Age' })).toHaveCount(0);
});
