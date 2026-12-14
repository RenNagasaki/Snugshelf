import { existsSync } from 'node:fs';
import { expect, test, type APIRequestContext, type BrowserContext, type ConsoleMessage, type Page, type Response } from '@playwright/test';
import { addScannedLibrary, apiSignInAdmin, createAdmin, signInForToken, waitForJob } from './helpers';

/**
 * Nachzug M3 (Ausstiegskriterium): Direct Play, Remux und Transcode mit echten Medien, ohne Mocks, dazu Admin „Aktivität“
 * mit einer echten Session (Zeile, Stoppen, Meldung im Player). Medien aus e2e/make-media.sh (lavfi, je Lauf erzeugt:
 * lokal von playwright.config.ts, in der CI im App-Container), Ordner `<E2E_MEDIA_PATH>/playback`. Eigenes Projekt
 * `<lauf>-media` nach `<lauf>-playback`, damit die echten Sessions die leere Aktivität in playback-admin.spec.ts nicht
 * stören. Ohne Medien (kein ffmpeg) übersprungen. Als eigener Admin `media-admin` (`createAdmin`, Limit `api` je User,
 * Nachzug m4-web 7d).
 * Plan player-playback-fixes: the same file runs again in WebKit (`<lauf>-media-webkit`, after `<lauf>-media` on the
 * same server) with its own admin and library name. `afterAll` removes the library, because a second library on the
 * same folder is refused (`library.folder_overlap`). Added: open-GOP remux plays through, seek-bar clicks, audio change
 * in remux (new stream revision, subtitle kept), subtitles above the control bar. A codec the engine cannot play skips.
 * Plan styled-subtitles (D134): an ASS sign of "Anime Probe" renders through libass on its canvas.
 */
test.describe.configure({ mode: 'serial' });

const folder = `${process.env.E2E_MEDIA_PATH ?? ''}/playback`;
// Lokal sieht der Test den Ordner, in der CI liegt er nur im App-Container (E2E_MEDIA_GENERATED=1 setzt die Pipeline).
const generatedInCi = process.env.E2E_MEDIA_GENERATED === '1';
const media = {
  directPlay: 'Direct Probe (2021)',
  remux: 'Remux Probe (2022)',
  transcode: 'Transcode Probe (2023)',
  openGopHevc: 'Open GOP HEVC (2024)',
  openGopH264: 'Open GOP H264 (2025)',
  twoAudio: 'Two Audio Probe (2026)',
  anime: 'Anime Probe (2024)',
} as const;
type Medium = keyof typeof media;
type Mode = 'directPlay' | 'remux' | 'transcode';
const generated = (medium: Medium) => generatedInCi || existsSync(`${folder}/${media[medium]}`);
const title = (medium: Medium) => media[medium].replace(/ \(\d{4}\)$/, '');
// The first keyframes of the open-GOP media (`keyframes` in make-media.sh); every one after 0 has leading pictures.
const openGopKeyframes = [0, 2.5, 4, 10] as const;
const codecs = {
  h264: 'video/mp4; codecs="avc1.64001f"',
  hevc: 'video/mp4; codecs="hvc1.1.6.L93.B0"',
} as const;
const subtitleText = 'Subtitle probe line';

interface Decided {
  readonly mode: string;
  readonly streamUrl: string;
  readonly audioStreamId: string | null;
  readonly subtitleStreamId: string | null;
  readonly audioTracks: readonly { streamId: string; language: string | null }[];
  readonly subtitleTracks: readonly { streamId: string; language: string | null }[];
}

interface Box {
  readonly x: number;
  readonly y: number;
  readonly width: number;
  readonly height: number;
}

let api: APIRequestContext;
let authorization = '';
let context: BrowserContext;
let page: Page;
let libraryId = '';
let viewer = { name: 'media-admin', password: 'media admin password 1' };
const ids: Partial<Record<Medium, string>> = {};
const sessions = new Set<string>();

test.skip(!generated('directPlay'), 'keine Testmedien (ffmpeg fehlt, e2e/make-media.sh)');

test.beforeAll(async ({ browser, browserName, playwright, baseURL }) => {
  // Drei Aufrufe unter dem Limit `auth` (Anmelden, Einlösen, Anmelden), jeder wartet nach 429 bis zu 90 s.
  test.setTimeout(330_000);
  const engine = browserName === 'chromium' ? '' : browserName;
  viewer = { ...viewer, name: engine === '' ? viewer.name : `${viewer.name}-${engine}` };
  api = await playwright.request.newContext({ baseURL });
  await createAdmin(api, await apiSignInAdmin(api), viewer.name, viewer.password);
  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  page.on('response', (r) => {
    if (isDecide(r) && r.ok()) void r.json().then((d: { sessionId: string }) => sessions.add(d.sessionId), () => undefined);
  });
  authorization = await signInForToken(page, viewer.name, viewer.password);
  libraryId = await addScannedLibrary(api, authorization, `Playback Media ${engine}`.trim(), 'movies', folder);
  const list = await api.get(`api/v1/items?libraryId=${libraryId}&kind=movie`, { headers: { authorization } });
  const items = ((await list.json()) as { items: { id: string; title: string }[] }).items;
  for (const medium of Object.keys(media) as Medium[]) {
    if (!generated(medium)) continue;
    ids[medium] = items.find((i) => i.title === title(medium))?.id;
    expect(ids[medium], `${title(medium)} in the library`).toBeDefined();
  }
});

test.afterAll(async () => {
  await context.close();
  // Closing the context does not end the playback sessions, and an open one blocks the deletion (409 item.in_use).
  for (const id of sessions) await api.delete(`api/v1/sessions/${id}`, { headers: { authorization } });
  if (libraryId !== '') {
    let jobId = '';
    await expect(async () => {
      const response = await api.delete(`api/v1/libraries/${libraryId}`, { headers: { authorization } });
      expect(response.status(), await response.text()).toBe(202);
      jobId = ((await response.json()) as { jobId: string }).jobId;
    }).toPass({ intervals: [1_000, 2_000, 5_000], timeout: 60_000 });
    await waitForJob(api, authorization, jobId);
  }
  await api.dispose();
});

/** Skips the test when the engine cannot play `codec` the way the mode needs it (MSE for HLS, `<video src>` otherwise). */
async function requireCodec(codec: keyof typeof codecs, mode: Mode, browserName: string) {
  const supported = await page.evaluate(
    ([type, viaMse]) => {
      if (!viaMse) return document.createElement('video').canPlayType(type) !== '';
      const scope = globalThis as unknown as Record<string, { isTypeSupported?: (t: string) => boolean } | undefined>;
      const source = scope.ManagedMediaSource ?? scope.MediaSource;
      return source?.isTypeSupported?.(type) === true;
    },
    [codecs[codec], mode !== 'directPlay'] as const,
  );
  test.skip(!supported, `${browserName} cannot play ${codecs[codec]} ${mode === 'directPlay' ? 'directly' : 'via MSE'} here`);
}

function isDecide(r: Response) {
  return r.url().endsWith('/api/v1/playback/decide') && r.request().method() === 'POST';
}

const video = (medium: Medium) => page.getByLabel(`Video: ${title(medium)}`);
const currentTime = (medium: Medium) => video(medium).evaluate((v: HTMLVideoElement) => v.currentTime);

/** Öffnet den Player, prüft den Modus aus `decide` und wartet, bis das Bild mindestens 2 s weitergelaufen ist. */
async function play(medium: Medium, mode: Mode): Promise<Decided> {
  const decided = page.waitForResponse(isDecide);
  await page.goto(`play/${ids[medium] ?? ''}`);
  const response = await decided;
  expect(response.status(), await response.text()).toBe(200);
  const decision = (await response.json()) as Decided;
  expect(decision.mode).toBe(mode);
  const label = { directPlay: 'original file', remux: 'full quality, repackaged', transcode: 'converted' }[mode];
  await expect(page.locator('.player-mode')).toContainText(`Playback: ${label}`);
  // Autoplay mit Ton darf scheitern (Player ohne `muted`): stumm schalten und starten, das erlaubt jeder Browser.
  await video(medium).evaluate(async (v: HTMLVideoElement) => {
    v.muted = true;
    if (v.paused) await v.play().catch(() => undefined);
  });
  await expect.poll(() => currentTime(medium), { timeout: 45_000 }).toBeGreaterThan(2);
  await expect(page.getByRole('alert')).toHaveCount(0);
  return decision;
}

/** Skips when the medium was not generated or the engine lacks the codec, otherwise plays it like `play`. */
async function playIfSupported(medium: Medium, mode: Mode, codec: keyof typeof codecs, browserName: string): Promise<Decided> {
  test.skip(!generated(medium), `${media[medium]} not generated (encoder missing, e2e/make-media.sh)`);
  await requireCodec(codec, mode, browserName);
  return play(medium, mode);
}

/** Wakes the controls with a pointer move over the stage and waits until the overlay is shown. */
async function showControls() {
  const stage = await page.locator('.player-stage').boundingBox();
  if (stage === null) throw new Error('player stage not rendered');
  await page.mouse.move(stage.x + stage.width / 2, stage.y + stage.height / 3);
  await page.mouse.move(stage.x + stage.width / 2 + 8, stage.y + stage.height / 3 + 8);
  await expect(page.locator('.player-overlay')).not.toHaveClass(/is-idle/);
}

const tracksButton = () => page.getByRole('button', { name: 'Audio & subtitles' });
const trackSelect = (label: 'Audio' | 'Subtitles') => page.locator('.player-panel').getByLabel(label, { exact: true });

async function openTracks() {
  await showControls();
  if ((await tracksButton().getAttribute('aria-expanded')) !== 'true') await tracksButton().click();
}

/** Changes a track in the open panel and returns the answer of the `decide` it starts. */
async function chooseTrack(label: 'Audio' | 'Subtitles', streamId: string): Promise<Decided> {
  const decided = page.waitForResponse(isDecide);
  await trackSelect(label).selectOption(streamId);
  const response = await decided;
  expect(response.status(), await response.text()).toBe(200);
  return (await response.json()) as Decided;
}

const revisionOf = (url: string) => /\/stream\/[^/]+\/[^/]+\/([^/]+)\/master\.m3u8/.exec(url)?.[1];

function overlaps(a: Box, b: Box) {
  return a.x < b.x + b.width && b.x < a.x + a.width && a.y < b.y + b.height && b.y < a.y + a.height;
}

test('Direct Play: MP4 mit H.264/AAC läuft über /files', async ({ browserName }) => {
  await requireCodec('h264', 'directPlay', browserName);
  const files = page.waitForRequest((r) => r.url().includes('/api/v1/files/'));
  await play('directPlay', 'directPlay');
  await files;
});

test('Remux: MKV mit H.264/AAC läuft über HLS', async ({ browserName }) => {
  await requireCodec('h264', 'remux', browserName);
  const segment = page.waitForRequest((r) => r.url().includes('/api/v1/stream/') && r.url().endsWith('.m4s'));
  await play('remux', 'remux');
  await segment;
});

test('Transcode: MPEG-4 läuft über HLS mit libx264', async ({ browserName }) => {
  await requireCodec('h264', 'transcode', browserName);
  const segment = page.waitForRequest((r) => r.url().includes('/api/v1/stream/') && r.url().endsWith('.m4s'));
  await play('transcode', 'transcode');
  await segment;
});

test('Aktivität mit echter Session: Zeile, Stoppen, Meldung im Player', async ({ browserName }) => {
  test.setTimeout(120_000);
  await requireCodec('h264', 'transcode', browserName);
  await play('transcode', 'transcode');
  const activity = await context.newPage();
  await activity.goto('admin');
  await expect(activity.getByRole('heading', { name: 'Now playing' })).toBeVisible();
  const row = activity.getByRole('row', { name: new RegExp(title('transcode')) });
  await expect(row).toBeVisible({ timeout: 20_000 });
  await expect(row).toContainText(viewer.name);
  await expect(row).toContainText('Transcode');
  await expect(row).toContainText('libx264');
  await row.getByRole('button', { name: `Stop ${title('transcode')} for ${viewer.name}` }).click();
  await expect(row).toHaveCount(0);
  await expect(page.getByRole('alert').filter({ hasText: 'Playback was stopped.' })).toBeVisible({ timeout: 30_000 });
  await activity.close();
});

for (const [medium, codec] of [
  ['openGopH264', 'h264'],
  ['openGopHevc', 'hevc'],
] as const) {
  test(`Open GOP remux (${codec}): plays from 0 past the third keyframe without a stall`, async ({ browserName }) => {
    test.setTimeout(120_000);
    await playIfSupported(medium, 'remux', codec, browserName);
    // WebKit stopped right before such a keyframe when its fragment carried a wrong presentation time.
    await expect.poll(() => currentTime(medium), { timeout: 20_000 }).toBeGreaterThan(openGopKeyframes[3] + 0.5);
    await expect(page.getByRole('alert')).toHaveCount(0);
  });
}

/** Plays past 10 s, then clicks the seek bar at 20 % and left of the thumb at 5 %: each lands within 2 s and plays on. */
async function seekByClicks(medium: Medium, browserName: string) {
  await playIfSupported(medium, 'remux', 'h264', browserName);
  await expect.poll(() => currentTime(medium), { timeout: 20_000 }).toBeGreaterThan(10);
  const duration = await video(medium).evaluate((v: HTMLVideoElement) => v.duration);
  for (const fraction of [0.2, 0.05]) {
    await showControls();
    const box = await page.locator('.player-seek').boundingBox();
    if (box === null) throw new Error('seek bar not rendered');
    const target = duration * fraction;
    await page.mouse.click(box.x + box.width * fraction, box.y + box.height / 2);
    await expect
      .poll(
        () =>
          video(medium).evaluate(
            (v: HTMLVideoElement, t: number) =>
              !v.seeking && Math.abs(v.currentTime - t) <= 2
                ? 'at target'
                : `currentTime ${String(v.currentTime)}, seeking ${String(v.seeking)}, error ${v.error?.message ?? 'none'}`,
            target,
          ),
        { timeout: 15_000, message: `currentTime within 2 s of ${String(target)}` },
      )
      .toBe('at target');
    const landed = await currentTime(medium);
    await expect.poll(() => currentTime(medium), { timeout: 15_000 }).toBeGreaterThan(landed + 1);
  }
  await expect(page.getByRole('alert')).toHaveCount(0);
}

test('Seek bar (closed GOP): a click at 20 % and then left of the thumb at 5 % seeks there and keeps playing', async ({ browserName }) => {
  test.setTimeout(120_000);
  await seekByClicks('remux', browserName);
});

test('Audio change in remux: new stream revision with the chosen track, subtitle kept', async ({ browserName }) => {
  test.setTimeout(120_000);
  const medium = 'twoAudio';
  const first = await playIfSupported(medium, 'remux', 'h264', browserName);
  const eng = first.audioTracks.find((a) => a.language !== null && /^(en|eng)$/.test(a.language));
  const ger = first.audioTracks.find((a) => a.language !== null && /^(ger|deu|de)$/.test(a.language));
  const subtitle = first.subtitleTracks.at(0);
  if (eng === undefined || ger === undefined || subtitle === undefined) throw new Error(`tracks missing in ${JSON.stringify(first)}`);
  expect(first.audioStreamId).toBe(eng.streamId);
  const oldRevision = revisionOf(first.streamUrl);
  expect(oldRevision, first.streamUrl).toBeDefined();

  await openTracks();
  const withSubtitle = await chooseTrack('Subtitles', subtitle.streamId);
  expect(withSubtitle.subtitleStreamId).toBe(subtitle.streamId);
  expect(withSubtitle.streamUrl).toBe(first.streamUrl);

  const newMaster = page.waitForRequest((r) => {
    const revision = revisionOf(r.url());
    return revision !== undefined && revision !== oldRevision;
  });
  const changed = await chooseTrack('Audio', ger.streamId);
  expect(changed.mode).toBe('remux');
  expect(changed.audioStreamId).toBe(ger.streamId);
  expect(changed.subtitleStreamId).toBe(subtitle.streamId);
  const newRevision = revisionOf(changed.streamUrl);
  expect(newRevision).toBeDefined();
  expect(newRevision).not.toBe(oldRevision);
  expect(changed.streamUrl.replace(`/${newRevision ?? ''}/`, `/${oldRevision ?? ''}/`)).toBe(first.streamUrl);
  expect(revisionOf((await newMaster).url())).toBe(newRevision);

  const atChange = await currentTime(medium);
  await expect.poll(() => currentTime(medium), { timeout: 30_000 }).toBeGreaterThan(atChange + 2);
  await openTracks();
  await expect(trackSelect('Audio')).toHaveValue(ger.streamId);
  await expect(trackSelect('Subtitles')).toHaveValue(subtitle.streamId);
  await expect(page.getByRole('alert')).toHaveCount(0);
});

test('Subtitles: the cue box sits above the control bar while the controls are shown', async ({ browserName }) => {
  test.setTimeout(120_000);
  const medium = 'twoAudio';
  const first = await playIfSupported(medium, 'remux', 'h264', browserName);
  const subtitle = first.subtitleTracks.at(0);
  if (subtitle === undefined) throw new Error(`no subtitle track in ${JSON.stringify(first)}`);
  await openTracks();
  await chooseTrack('Subtitles', subtitle.streamId);
  const cues = page.locator('.player-subtitles');
  await expect(cues).toHaveText(subtitleText, { timeout: 15_000 });
  await expect(cues).toBeVisible();
  await expect(page.locator('.player-stage')).toHaveAttribute('data-subtitle-renderer', 'webvtt');

  const separated = async () => {
    const [cueBox, bottomBox] = await Promise.all([cues.boundingBox(), page.locator('.player-bottom').boundingBox()]);
    if (cueBox === null || bottomBox === null) return `boxes missing: ${JSON.stringify({ cueBox, bottomBox })}`;
    return overlaps(cueBox, bottomBox) ? `overlap: ${JSON.stringify({ cueBox, bottomBox })}` : 'separate';
  };
  // With the panel open (tallest control area) and again with only the bar after closing it.
  await expect.poll(separated, { timeout: 5_000 }).toBe('separate');
  await tracksButton().click();
  await expect(page.locator('.player-panel')).toHaveCount(0);
  await showControls();
  await expect.poll(separated, { timeout: 5_000 }).toBe('separate');
  await expect(cues).toHaveText(subtitleText);
});

interface RedPixels {
  readonly topLeft: number;
  readonly bottom: number;
}

interface Sample {
  readonly red: RedPixels;
  /** `currentTime` right after the screenshot. */
  readonly after: number;
}

/** Counts strongly red pixels (R >= 200, G <= 60, B <= 60) of the video box; the browser decodes the screenshot itself. */
async function redPixels(): Promise<Sample> {
  const png = await page.locator('.player-video').screenshot({ animations: 'allow' });
  return page.evaluate(async (base64) => {
    const after = document.querySelector<HTMLVideoElement>('video.player-video')?.currentTime ?? Number.NaN;
    const bytes = Uint8Array.from(atob(base64), (c) => c.charCodeAt(0));
    const bitmap = await createImageBitmap(new Blob([bytes], { type: 'image/png' }));
    const canvas = document.createElement('canvas');
    canvas.width = bitmap.width;
    canvas.height = bitmap.height;
    const context = canvas.getContext('2d');
    if (context === null) throw new Error('no 2d context');
    context.drawImage(bitmap, 0, 0);
    const { data, width, height } = context.getImageData(0, 0, bitmap.width, bitmap.height);
    let topLeft = 0;
    let bottom = 0;
    for (let y = 0; y < height; y++) {
      for (let x = 0; x < width; x++) {
        const i = (y * width + x) * 4;
        if ((data[i] ?? 0) < 200 || (data[i + 1] ?? 255) > 60 || (data[i + 2] ?? 255) > 60) continue;
        if (y >= height / 2) bottom++;
        else if (x < width / 2) topLeft++;
      }
    }
    return { red: { topLeft, bottom }, after };
  }, png.toString('base64'));
}

/** Screenshots while `currentTime` stays inside [from, to] before and after the shot; at least one is required. */
async function samplesBetween(medium: Medium, from: number, to: number): Promise<RedPixels[]> {
  const samples: RedPixels[] = [];
  for (;;) {
    const before = await currentTime(medium);
    if (before > to) break;
    if (before < from) {
      await expect.poll(() => currentTime(medium), { intervals: [50], timeout: 15_000 }).toBeGreaterThanOrEqual(from);
      continue;
    }
    const sample = await redPixels();
    if (sample.after <= to) samples.push(sample.red);
  }
  expect(samples.length, `screenshots between ${String(from)} s and ${String(to)} s`).toBeGreaterThan(0);
  return samples;
}

/** Same box within a pixel (sub-pixel offsets of the letterbox math). */
function sameBox(a: Box | null, b: Box | null) {
  if (a === null || b === null) return `boxes missing: ${JSON.stringify({ a, b })}`;
  const close = Math.abs(a.x - b.x) <= 1 && Math.abs(a.y - b.y) <= 1 && Math.abs(a.width - b.width) <= 1 && Math.abs(a.height - b.height) <= 1;
  return close ? 'same' : `different: ${JSON.stringify({ a, b })}`;
}

// libass logs its font selection only while it renders an event that shows text or a drawing (the sign at 5 to 8 s).
const renderLog = /JASSUB: fontselect: /;
const workerCanvasUncaptured = 'Playwright WebKit captures no canvas drawn by a worker (probe 2026-11-30)';

test('Subtitles: ASS typesetting renders through libass', async ({ browserName }) => {
  test.setTimeout(180_000);
  const medium = 'anime';
  test.skip(!generated(medium), `${media[medium]} not generated (encoder missing, e2e/make-media.sh)`);
  const offscreen = await page.evaluate(() => typeof OffscreenCanvas !== 'undefined');
  test.skip(!offscreen, `${browserName} has no OffscreenCanvas, JASSUB cannot run`);
  const pixels = browserName !== 'webkit';
  if (!pixels) test.info().annotations.push({ type: 'skip pixel checks', description: workerCanvasUncaptured });
  const logs: string[] = [];
  const collect = (message: ConsoleMessage) => {
    logs.push(message.text());
  };
  page.on('console', collect);
  // Without the fade the overlay is transparent as soon as it is idle: WebKit under CI load stalled the 0.25 s transition.
  await page.emulateMedia({ reducedMotion: 'reduce' });
  try {
    const first = await playIfSupported(medium, 'remux', 'h264', browserName);
    const subtitle = first.subtitleTracks.at(0);
    if (subtitle === undefined) throw new Error(`no subtitle track in ${JSON.stringify(first)}`);
    await video(medium).evaluate((v: HTMLVideoElement) => {
      v.pause();
      v.currentTime = 0;
    });

    await openTracks();
    await chooseTrack('Subtitles', subtitle.streamId);
    const stage = page.locator('.player-stage');
    const canvas = page.locator('canvas.player-subtitles-ass');
    await expect(stage).toHaveAttribute('data-subtitle-renderer', 'libass', { timeout: 30_000 });
    await expect(canvas).toHaveCount(1);
    await tracksButton().click();
    await expect(page.locator('.player-panel')).toHaveCount(0);

    // The controls hide only while playing: play until they are gone, then start again at 0 without touching the stage.
    // A quarter of the speed: a WebKit screenshot takes up to 2 s, the windows below are 2 s of media time.
    await page.mouse.move(1, 1);
    await video(medium).evaluate(async (v: HTMLVideoElement) => {
      await v.play();
    });
    const overlay = page.locator('.player-overlay');
    await expect(overlay).toHaveClass(/is-idle/, { timeout: 15_000 });
    await expect.poll(() => overlay.evaluate((e) => getComputedStyle(e).opacity)).toBe('0');
    await video(medium).evaluate((v: HTMLVideoElement) => {
      v.playbackRate = 0.25;
      v.currentTime = 0;
    });
    await expect.poll(() => currentTime(medium), { intervals: [50] }).toBeLessThan(1);

    if (pixels) {
      for (const sample of await samplesBetween(medium, 0, 4.5)) expect(sample).toEqual({ topLeft: 0, bottom: 0 });
      for (const sample of await samplesBetween(medium, 5.5, 7.5)) {
        expect(sample.bottom).toBe(0);
        expect(sample.topLeft).toBeGreaterThan(100);
      }
    } else {
      await expect.poll(async () => sameBox(await canvas.boundingBox(), await video(medium).boundingBox())).toBe('same');
      expect(logs.filter((line) => renderLog.test(line)), 'libass render log before the sign').toEqual([]);
      await expect.poll(() => currentTime(medium), { intervals: [50], timeout: 30_000 }).toBeGreaterThan(5.5);
      await expect.poll(() => logs.some((line) => renderLog.test(line)), { timeout: 15_000 }).toBe(true);
      await expect(canvas).toHaveCount(1);
    }
    await expect(stage).toHaveAttribute('data-subtitle-renderer', 'libass');
    await expect(page.getByRole('alert')).toHaveCount(0);
  } finally {
    page.off('console', collect);
    await page.emulateMedia({ reducedMotion: null });
  }
});

// Last: an open-GOP seek lands next to leading pictures, the case the operator saw as "seeking does not work".
test('Seek bar (open GOP): a click at 20 % and then left of the thumb at 5 % seeks there and keeps playing', async ({ browserName }) => {
  test.setTimeout(120_000);
  // Chromium's software H.264 decoder (and WebKit on Linux) rejects the MMCO after a non-IDR keyframe of open-GOP
  // sources with B-pyramid; the player then asks once for a forced transcode of the session (D157 (10)).
  // The body is read in a route: `request.postDataJSON()` comes back null in Chromium (livetv-livehls.spec.ts).
  const fallbacks: { status: number; body: string }[] = [];
  const decideRoute = '**/api/v1/playback/decide';
  await page.route(decideRoute, async (route) => {
    const body = route.request().postDataJSON() as { fallback?: string } | null;
    if (body?.fallback !== 'decodeError') {
      await route.fallback();
      return;
    }
    const response = await route.fetch();
    fallbacks.push({ status: response.status(), body: await response.text() });
    await route.fulfill({ response });
  });
  try {
    await seekByClicks('openGopH264', browserName);
  } finally {
    await page.unroute(decideRoute);
  }
  test.info().annotations.push({ type: 'fallback decides', description: String(fallbacks.length) });
  expect(fallbacks.length, 'no decode error, or exactly one fallback decide').toBeLessThanOrEqual(1);
  for (const answer of fallbacks) {
    expect(answer.status, answer.body).toBe(200);
    const decided = JSON.parse(answer.body) as { mode: string; reasons: string[] };
    expect(decided.mode).toBe('transcode');
    expect(decided.reasons).toContain('client_decode_error');
  }
});
