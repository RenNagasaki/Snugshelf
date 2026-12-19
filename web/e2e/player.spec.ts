import { expect, test, type APIRequestContext, type BrowserContext, type Page, type Route } from '@playwright/test';
import { addScannedLibrary, admin, apiSignInAdmin, expectNoAxeViolations, removeLibrary, signIn } from './helpers';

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
let authorization = '';
let context: BrowserContext;
let page: Page;
let libraryId = '';
let showId = '';
let episodeId = '';

test.beforeAll(async ({ browser, playwright, baseURL }) => {
  test.setTimeout(240_000);
  expect(process.env.E2E_MEDIA_PATH, 'E2E_MEDIA_PATH fehlt').toBeDefined();
  api = await playwright.request.newContext({ baseURL });
  authorization = await apiSignInAdmin(api);
  const headers = { authorization };
  libraryId = await addScannedLibrary(api, authorization, library, 'shows', media);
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
  await removeLibrary(api, authorization, libraryId);
  await api.dispose();
});

const json = (route: Route, body: unknown, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) });

/**
 * Mockt `decide` (HLS-Weg), das Manifest mit `streamStatus` und die Session mit `session`. Gibt die Zahl der
 * `decide`-Aufrufe zurück.
 */
async function mockPlayback(streamStatus: number, session: Record<string, unknown>, target: Page = page) {
  const counter = { decide: 0, getSession: 0, bodies: [] as Record<string, unknown>[] };
  await target.route('**/api/v1/playback/decide', async (route) => {
    counter.decide += 1;
    counter.bodies.push(route.request().postDataJSON() as Record<string, unknown>);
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
  await target.route(`**/api/v1/stream/${fakeSession}/**`, (route) => json(route, { code: streamStatus === 429 ? 'playback.limit_reached' : 'playback.session_ended' }, streamStatus));
  await target.route(`**/api/v1/sessions/${fakeSession}**`, async (route) => {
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

test('Unter dem Player: Regal-Knöpfe und Playlist, kein Abspielknopf; Lieblingsregal schaltet um', async () => {
  await mockPlayback(429, { state: 'dormant', blockedBy: 'limit' });
  await openPlayer();
  const status = page.getByRole('group', { name: 'Your status' });
  const topShelf = status.getByRole('button', { name: 'Top shelf' });
  await expect(topShelf).toHaveAttribute('aria-pressed', 'false');
  await expect(status.getByRole('button', { name: 'To-watch shelf' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Playlist', exact: true })).toBeVisible();
  await expect(page.locator('.player-actions').getByRole('link', { name: /^(Play|Resume|From start)$/ })).toHaveCount(0);

  const saved = page.waitForResponse((r) => r.url().includes(`/items/${episodeId}/state`) && r.request().method() === 'PUT');
  await topShelf.click();
  expect((await saved).ok()).toBe(true);
  await expect(topShelf).toHaveAttribute('aria-pressed', 'true');
  const detail = await api.get(`api/v1/items/${episodeId}`, { headers: { authorization } });
  expect(((await detail.json()) as { userState: { favorite: boolean } }).userState.favorite).toBe(true);
  await expectNoAxeViolations(page);

  const reset = page.waitForResponse((r) => r.url().includes(`/items/${episodeId}/state`) && r.request().method() === 'PUT');
  await topShelf.click();
  expect((await reset).ok()).toBe(true);
  await expect(topShelf).toHaveAttribute('aria-pressed', 'false');
});

test('Qualität im Player: Original zuerst, Wechsel ruft decide mit sessionId, Position und maxResolution', async () => {
  const counter = await mockPlayback(429, { state: 'dormant', blockedBy: 'limit' });
  await openPlayer();
  await expect(page.getByRole('alert').filter({ hasText: 'The playback limit is reached.' })).toBeVisible();
  await page.getByRole('button', { name: 'Quality: Original' }).click();
  const select = page.getByRole('combobox', { name: 'Quality' });
  await expect(select.locator('option')).toHaveText(['Original', '4K (2160p)', '1080p', '720p', '480p']);
  await expect(select).toHaveValue('original');
  await expectNoAxeViolations(page);

  await select.selectOption('720p');
  await expect(page.getByRole('button', { name: 'Quality: 720p' })).toBeVisible();
  expect(counter.decide).toBe(2);
  const [first, second] = counter.bodies as [Record<string, unknown>, Record<string, unknown>];
  expect((first.deviceProfile as Record<string, unknown>).maxResolution).toBeUndefined();
  expect(second.sessionId).toBe(fakeSession);
  expect(typeof second.positionTicks).toBe('number');
  expect((second.deviceProfile as Record<string, unknown>).maxResolution).toBe('720p');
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

  await reloaded.getByLabel('Audio language').selectOption({ label: 'as in your settings' });
  await reloaded.getByLabel('Subtitles').selectOption({ label: 'as in your settings' });
  await reloaded.getByRole('button', { name: 'Save show tracks' }).click();
  await expect(reloaded.getByText('Track settings for this show saved.')).toBeVisible();
  const prefs = await api.get(`api/v1/items/${showId}/playback-prefs`, { headers: { authorization } });
  const stored = (await prefs.json()) as Record<string, unknown>;
  expect([stored.audioLang ?? null, stored.subtitleMode ?? null, stored.subtitleLang ?? null]).toEqual([null, null, null]);
});

test('Output device: hidden without labelled outputs; a chosen output decides again with its channels', async () => {
  await mockPlayback(429, { state: 'dormant', blockedBy: 'limit' });
  await openPlayer();
  await expect(page.getByRole('alert').filter({ hasText: 'The playback limit is reached.' })).toBeVisible();
  await page.getByRole('button', { name: 'Audio & subtitles' }).click();
  await expect(page.getByText('Output device')).toHaveCount(0);

  // Stubbed device APIs (D155): labelled outputs for setSinkId, an AudioContext that reports 8 channels for the receiver.
  const stubbed = await context.newPage();
  await stubbed.addInitScript(() => {
    const outputs = [
      { kind: 'audiooutput', deviceId: 'default', label: 'Default - Speakers', groupId: 'g' },
      { kind: 'audiooutput', deviceId: 'avr', label: 'AV receiver', groupId: 'g' },
    ];
    Object.defineProperty(navigator, 'mediaDevices', {
      configurable: true,
      value: Object.assign(new EventTarget(), { enumerateDevices: () => Promise.resolve(outputs) }),
    });
    Object.defineProperty(HTMLMediaElement.prototype, 'setSinkId', { configurable: true, value: () => Promise.resolve() });
    class FakeAudioContext {
      private sink = '';
      get destination() {
        return { maxChannelCount: this.sink === 'avr' ? 8 : 2 };
      }
      setSinkId(id: string) {
        this.sink = id;
        return Promise.resolve();
      }
      close() {
        return Promise.resolve();
      }
    }
    Object.defineProperty(window, 'AudioContext', { configurable: true, value: FakeAudioContext });
    localStorage.removeItem('snugshelf.player.audioOutput');
  });
  try {
    const counter = await mockPlayback(429, { state: 'dormant', blockedBy: 'limit' }, stubbed);
    await stubbed.goto(`play/${episodeId}`);
    await expect(stubbed.getByRole('alert').filter({ hasText: 'The playback limit is reached.' })).toBeVisible();
    await stubbed.getByRole('button', { name: 'Audio & subtitles' }).click();
    const select = stubbed.getByRole('combobox', { name: 'Output device' });
    await expect(select.locator('option')).toHaveText(['Default', 'AV receiver']);
    const before = counter.decide;

    await select.selectOption('avr');

    await expect.poll(() => counter.decide).toBe(before + 1);
    const aac = (body: Record<string, unknown>) => (body.deviceProfile as { audio: { codec: string; maxChannels?: number }[] }).audio.find((a) => a.codec === 'aac')?.maxChannels;
    const first = counter.bodies[0];
    const last = counter.bodies.at(-1) as Record<string, unknown>;
    expect(aac(first)).toBe(2);
    expect(aac(last)).toBe(6);
    expect(last.sessionId).toBe(fakeSession);
    expect(typeof last.positionTicks).toBe('number');
    expect(await stubbed.evaluate(() => localStorage.getItem('snugshelf.player.audioOutput'))).toBe(JSON.stringify({ deviceId: 'avr', label: 'AV receiver' }));
  } finally {
    await stubbed.close();
  }
});
