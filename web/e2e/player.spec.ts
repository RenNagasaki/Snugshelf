import { expect, test, type APIRequestContext, type BrowserContext, type Page, type Route } from '@playwright/test';
import { admin, expectNoAxeViolations, signIn, waitForJob } from './helpers';

/**
 * M3 Welle 2 (Plan `m3-player-web`): Ablauf nach einem Abspielfehler (ARCHITECTURE §7, D35) und Spurwahl je Serie (D83).
 * Ohne echte Medien: `decide` ist per `page.route` gemockt (`mode: remux`, Session-Id nur im Test), der HLS-Weg (hls.js)
 * bekommt 429 bzw. 401 auf das Manifest, `GET /sessions/{id}` liefert den Zweig (Review M-6). Direct Play prüft nur Vitest.
 * Eigene Bibliothek auf e2e/fixtures/media/player (leere Folge), Projekte `<lauf>-playback` nach `<lauf>-browse`.
 */
test.describe.configure({ mode: 'serial' });

const library = 'Player Shows';
const media = `${process.env.E2E_MEDIA_PATH ?? ''}/player/shows`;
const fakeSession = '00000000-0000-4000-8000-00000000e2e1';
let api: APIRequestContext;
let token = '';
let context: BrowserContext;
let page: Page;
let libraryId = '';
let showId = '';
let episodeId = '';

test.beforeAll(async ({ browser, playwright, baseURL }) => {
  test.setTimeout(240_000);
  expect(process.env.E2E_MEDIA_PATH, 'E2E_MEDIA_PATH fehlt').toBeDefined();
  api = await playwright.request.newContext({ baseURL });
  await expect(async () => {
    const response = await api.post('api/v1/auth/login', { data: { username: admin.name, password: admin.password } });
    expect(response.status()).toBe(200);
    token = ((await response.json()) as { accessToken: string }).accessToken;
  }).toPass({ intervals: [5_000, 10_000, 15_000], timeout: 120_000 });
  const headers = { Authorization: `Bearer ${token}` };
  const created = await api.post('api/v1/libraries', { headers, data: { name: library, type: 'shows', folders: [media] } });
  expect(created.status(), await created.text()).toBe(201);
  libraryId = ((await created.json()) as { id: string }).id;
  const scan = await api.post(`api/v1/libraries/${libraryId}/scan`, { headers, data: null });
  await waitForJob(api, `Bearer ${token}`, ((await scan.json()) as { jobId: string }).jobId);
  const first = async (kind: string) => {
    const list = await api.get(`api/v1/items?libraryId=${libraryId}&kind=${kind}`, { headers });
    const items = ((await list.json()) as { items: { id: string }[] }).items;
    expect(items.length, `${kind} in ${library}`).toBeGreaterThan(0);
    return items[0]?.id ?? '';
  };
  showId = await first('show');
  episodeId = await first('episode');

  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  await signIn(page, admin.name, admin.password);
});

test.afterAll(async () => {
  await context.close();
  const headers = { Authorization: `Bearer ${token}` };
  const response = await api.delete(`api/v1/libraries/${libraryId}`, { headers });
  if (response.status() === 202) await waitForJob(api, `Bearer ${token}`, ((await response.json()) as { jobId: string }).jobId);
  await api.dispose();
});

const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) });

/**
 * Mockt `decide` (HLS-Weg), das Manifest mit `streamStatus` und die Session mit `session`. Gibt die Zahl der
 * `decide`-Aufrufe zurück.
 */
async function mockPlayback(streamStatus: number, session: Record<string, unknown>) {
  const counter = { decide: 0, getSession: 0 };
  await page.route('**/api/v1/playback/decide', async (route) => {
    counter.decide += 1;
    await json(route, {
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
    });
  });
  await page.route(`**/api/v1/stream/${fakeSession}/**`, (route) => json(route, { code: streamStatus === 429 ? 'playback.limit_reached' : 'playback.session_ended' }, streamStatus));
  await page.route(`**/api/v1/sessions/${fakeSession}**`, async (route) => {
    if (route.request().method() === 'GET') counter.getSession += 1;
    await json(route, { id: fakeSession, itemId: episodeId, mode: 'remux', ...session });
  });
  return counter;
}

async function openPlayer() {
  await page.goto(`play/${episodeId}`);
  await expect(page.getByRole('heading', { name: /^Playing / })).toBeVisible();
}

test.afterEach(async () => {
  await page.unrouteAll({ behavior: 'ignoreErrors' });
});

test('429 auf dem Manifest → GET /sessions/{id} → Limit-Meldung mit erneutem Versuch', async () => {
  const counter = await mockPlayback(429, { state: 'dormant', blockedBy: 'limit' });
  await openPlayer();
  await expect(page.getByRole('alert').filter({ hasText: 'The playback limit is reached.' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Try again' })).toBeVisible();
  expect(counter.getSession).toBe(1);
  expect(counter.decide).toBe(1);
  await expectNoAxeViolations(page);
});

test('Replaced → Meldung ohne neuen decide', async () => {
  const counter = await mockPlayback(401, { state: 'ended', endReason: 'replaced' });
  await openPlayer();
  await expect(page.getByRole('alert').filter({ hasText: 'Playback continued on another device or tab.' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Try again' })).toHaveCount(0);
  // Kein Neustart: auch nach einer Weile nur der eine decide.
  await page.waitForTimeout(2_000);
  expect(counter.decide).toBe(1);
  await expectNoAxeViolations(page);
});

test('Admin-Stopp (Stopped) → „Wiedergabe wurde beendet“', async () => {
  const counter = await mockPlayback(401, { state: 'ended', endReason: 'stopped' });
  await openPlayer();
  await expect(page.getByRole('alert').filter({ hasText: 'Playback was stopped.' })).toBeVisible();
  expect(counter.decide).toBe(1);
});

test('Spurwahl je Serie: speichern, neu laden, zurücksetzen', async () => {
  await page.goto(`item/${showId}`);
  const panel = page.getByRole('form', { name: 'Tracks for this show' });
  await expect(panel).toBeVisible();
  await expectNoAxeViolations(page);
  await panel.getByLabel('Audio language').selectOption({ label: 'German' });
  await panel.getByLabel('Subtitles').selectOption({ label: 'always' });
  await panel.getByRole('button', { name: 'Save show tracks' }).click();
  await expect(panel.getByText('Track settings for this show saved.')).toBeVisible();

  await page.reload();
  const reloaded = page.getByRole('form', { name: 'Tracks for this show' });
  await expect(reloaded.getByLabel('Audio language')).toHaveValue('ger');
  await expect(reloaded.getByLabel('Subtitles')).toHaveValue('always');

  await reloaded.getByLabel('Audio language').selectOption({ label: 'as in my account' });
  await reloaded.getByLabel('Subtitles').selectOption({ label: 'as in my account' });
  await reloaded.getByRole('button', { name: 'Save show tracks' }).click();
  await expect(reloaded.getByText('Track settings for this show saved.')).toBeVisible();
  const prefs = await api.get(`api/v1/items/${showId}/playback-prefs`, { headers: { Authorization: `Bearer ${token}` } });
  const stored = (await prefs.json()) as Record<string, unknown>;
  expect([stored.audioLang ?? null, stored.subtitleMode ?? null, stored.subtitleLang ?? null]).toEqual([null, null, null]);
});
