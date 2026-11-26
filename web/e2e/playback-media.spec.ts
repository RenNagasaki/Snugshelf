import { existsSync } from 'node:fs';
import { expect, test, type APIRequestContext, type BrowserContext, type Page } from '@playwright/test';
import { addScannedLibrary, apiSignInAdmin, createAdmin, removeLibrary, signInForToken } from './helpers';

/**
 * Nachzug M3 (Ausstiegskriterium): Direct Play, Remux und Transcode mit echten Medien, ohne Mocks, dazu Admin „Aktivität“
 * mit einer echten Session (Zeile, Stoppen, Meldung im Player). Medien aus e2e/make-media.sh (lavfi, je Lauf erzeugt:
 * lokal von playwright.config.ts, in der CI im App-Container), Ordner `<E2E_MEDIA_PATH>/playback`. Eigenes Projekt
 * `<lauf>-media` nach `<lauf>-playback`, damit die echten Sessions die leere Aktivität in playback-admin.spec.ts nicht
 * stören. Ohne Medien (kein ffmpeg) übersprungen. Als eigener Admin `media-admin` (`createAdmin`, Limit `api` je User,
 * Nachzug m4-web 7d).
 */
test.describe.configure({ mode: 'serial' });

const library = 'Playback Media';
const folder = `${process.env.E2E_MEDIA_PATH ?? ''}/playback`;
// Lokal sieht der Test den Ordner, in der CI liegt er nur im App-Container (E2E_MEDIA_GENERATED=1 setzt die Pipeline).
const generated = process.env.E2E_MEDIA_GENERATED === '1' || existsSync(`${folder}/Direct Probe (2021)`);
const titles = { directPlay: 'Direct Probe', remux: 'Remux Probe', transcode: 'Transcode Probe' } as const;
type Mode = keyof typeof titles;
const viewer = { name: 'media-admin', password: 'media admin password 1' };

let api: APIRequestContext;
let authorization = '';
let context: BrowserContext;
let page: Page;
let libraryId = '';
const ids: Partial<Record<Mode, string>> = {};

test.skip(!generated, 'keine Testmedien (ffmpeg fehlt, e2e/make-media.sh)');

test.beforeAll(async ({ browser, playwright, baseURL }) => {
  // Drei Aufrufe unter dem Limit `auth` (Anmelden, Einlösen, Anmelden), jeder wartet nach 429 bis zu 90 s.
  test.setTimeout(330_000);
  api = await playwright.request.newContext({ baseURL });
  await createAdmin(api, await apiSignInAdmin(api), viewer.name, viewer.password);
  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  authorization = await signInForToken(page, viewer.name, viewer.password);
  libraryId = await addScannedLibrary(api, authorization, library, 'movies', folder);
  const list = await api.get(`api/v1/items?libraryId=${libraryId}&kind=movie`, { headers: { authorization } });
  const items = ((await list.json()) as { items: { id: string; title: string }[] }).items;
  for (const mode of Object.keys(titles) as Mode[]) {
    ids[mode] = items.find((i) => i.title === titles[mode])?.id;
    expect(ids[mode], `${titles[mode]} in ${library}`).toBeDefined();
  }
});

test.afterAll(async () => {
  await context.close();
  await removeLibrary(api, authorization, libraryId);
  await api.dispose();
});

/** Öffnet den Player, prüft den Modus aus `decide` und wartet, bis das Bild mindestens 2 s weitergelaufen ist. */
async function play(mode: Mode) {
  const decided = page.waitForResponse((r) => r.url().endsWith('/api/v1/playback/decide') && r.request().method() === 'POST');
  await page.goto(`play/${ids[mode] ?? ''}`);
  const response = await decided;
  expect(response.status(), await response.text()).toBe(200);
  expect(((await response.json()) as { mode: string }).mode).toBe(mode);
  const label = { directPlay: 'Direct Play', remux: 'Remux', transcode: 'Transcode' }[mode];
  await expect(page.locator('.player-mode')).toContainText(`Playback: ${label}`);
  const video = page.getByLabel(`Video: ${titles[mode]}`);
  // Autoplay mit Ton darf scheitern (Player ohne `muted`): stumm schalten und starten, das erlaubt jeder Browser.
  await video.evaluate(async (v: HTMLVideoElement) => {
    v.muted = true;
    if (v.paused) await v.play().catch(() => undefined);
  });
  await expect.poll(() => video.evaluate((v: HTMLVideoElement) => v.currentTime), { timeout: 45_000 }).toBeGreaterThan(2);
  await expect(page.getByRole('alert')).toHaveCount(0);
}

test('Direct Play: MP4 mit H.264/AAC läuft über /files', async () => {
  const files = page.waitForRequest((r) => r.url().includes('/api/v1/files/'));
  await play('directPlay');
  await files;
});

test('Remux: MKV mit H.264/AAC läuft über HLS', async () => {
  const segment = page.waitForRequest((r) => r.url().includes('/api/v1/stream/') && r.url().endsWith('.m4s'));
  await play('remux');
  await segment;
});

test('Transcode: MPEG-4 läuft über HLS mit libx264', async () => {
  const segment = page.waitForRequest((r) => r.url().includes('/api/v1/stream/') && r.url().endsWith('.m4s'));
  await play('transcode');
  await segment;
});

test('Aktivität mit echter Session: Zeile, Stoppen, Meldung im Player', async () => {
  test.setTimeout(120_000);
  await play('transcode');
  const activity = await context.newPage();
  await activity.goto('admin/activity');
  await expect(activity.getByRole('heading', { name: 'Activity' })).toBeVisible();
  const row = activity.getByRole('row', { name: new RegExp(titles.transcode) });
  await expect(row).toBeVisible({ timeout: 20_000 });
  await expect(row).toContainText(viewer.name);
  await expect(row).toContainText('Transcode');
  await expect(row).toContainText('libx264');
  await row.getByRole('button', { name: `Stop ${titles.transcode} for ${viewer.name}` }).click();
  await expect(row).toHaveCount(0);
  await expect(page.getByRole('alert').filter({ hasText: 'Playback was stopped.' })).toBeVisible({ timeout: 30_000 });
  await activity.close();
});
