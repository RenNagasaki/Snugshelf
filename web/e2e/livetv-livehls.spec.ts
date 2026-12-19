import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { expect, test, type APIRequestContext, type Page, type TestInfo } from '@playwright/test';
import { expectNoAxeViolations, signInForToken } from './helpers';
import {
  correctionMinSeconds,
  describeFreeze,
  hostFreezes,
  judgeBoundaries,
  writeOrigin,
  type Boundary,
  type CurrentTimeWrite,
  type Judgment,
  type MediaEvent,
  type MediaSample,
  type Recording,
} from './liveBoundaryJudgment';
import { coldStartMs, createChannel, expectShownNearPlanned, livetvAdmin, livetvMediaReady, readLivetvSetup } from './livetv';

/**
 * Shared live HLS (plan `m6-livehls` owns this file), exit criteria in `<run>-livetv` (Chromium) and
 * `<run>-livetv-webkit`: tune-in within 1 s of the planned position, three program boundaries with different sources
 * without a stall, pause beyond the window into timeshift and back to live, a channel deleted while playing ends `gone`.
 * Plan `unified-player` added the shared controls: an in-place seek and back to live in every project, the programs
 * list, axe while playing, and in the Chromium `prefix` run a seek to the program start through a shift stream.
 * The servers run the small live profiles (`serve.mjs`, `.gitlab-ci.yml` job `e2e`) and the default run settings.
 */
test.describe.configure({ mode: 'serial' });

/** Defaults of `LiveTvSettings` the timeshift and gone tests depend on. */
const segmentSeconds = 6;
const windowSegments = 6;

/** Reserved range of `m6-livehls` (LIVE_TV "Wave 0e additions"): base + project offset + channel index. */
const numberBase = 8000;
const projectOffsets: ReadonlyMap<string, number> = new Map([
  ['prefix-livetv', 0],
  ['prefix-livetv-webkit', 10],
  ['lan-livetv', 20],
  ['lan-livetv-webkit', 30],
]);
const channelIndex = { long: 0, short: 1, gone: 2 } as const;

// The 120 s source only in the Chromium prefix run; the other projects stay on the 30 s sources.
const longTitles = ['Direct Probe', 'Two Audio Probe', 'Transcode Probe'];
const shortTitles = ['Direct Probe', 'Remux Probe', 'Two Audio Probe'];

interface ChannelSpec {
  readonly name: string;
  readonly titles: readonly string[];
  readonly number: number;
}

function channelNumber(testInfo: TestInfo, index: number): number {
  const offset = projectOffsets.get(testInfo.project.name);
  if (offset === undefined) throw new Error(`no channel number offset for project ${testInfo.project.name}`);
  return numberBase + offset + index;
}

function boundaryChannel(testInfo: TestInfo): ChannelSpec {
  return testInfo.project.name === 'prefix-livetv'
    ? { name: 'Live HLS long', titles: longTitles, number: channelNumber(testInfo, channelIndex.long) }
    : { name: `Live HLS short ${testInfo.project.name}`, titles: shortTitles, number: channelNumber(testInfo, channelIndex.short) };
}

async function libraryTitles(api: APIRequestContext, authorization: string, libraryId: string): Promise<readonly string[]> {
  const list = await api.get(`api/v1/items?libraryId=${libraryId}&kind=movie`, { headers: { authorization } });
  expect(list.status(), await list.text()).toBe(200);
  return ((await list.json()) as { items: { title: string }[] }).items.map((i) => i.title);
}

async function channelByName(api: APIRequestContext, authorization: string, name: string): Promise<string | null> {
  const list = await api.get('api/v1/channels', { headers: { authorization } });
  expect(list.status(), await list.text()).toBe(200);
  return ((await list.json()) as { id: string; name: string }[]).find((c) => c.name === name)?.id ?? null;
}

async function deleteChannel(api: APIRequestContext, authorization: string, id: string) {
  const headers = { authorization };
  const deleted = await api.delete(`api/v1/channels/${id}`, { headers });
  expect(deleted.status(), await deleted.text()).toBe(204);
  expect((await api.get(`api/v1/channels/${id}`, { headers })).status()).toBe(404);
}

/**
 * Live HLS channel with the audio rule `eng`: found by name (one run across the tests of a project) or created.
 * `E2E_FRESH_CHANNEL=1` (repeat runs, `tools/e2e-repeat.sh`) recreates it, so every test tunes into a just-started run as in CI.
 */
async function liveChannel(api: APIRequestContext, authorization: string, libraryId: string, spec: ChannelSpec): Promise<string> {
  const existing = await channelByName(api, authorization, spec.name);
  if (existing !== null && process.env.E2E_FRESH_CHANNEL !== '1') return existing;
  if (existing !== null) await deleteChannel(api, authorization, existing);
  const id = await createChannel(api, authorization, { name: spec.name, libraryId, playback: 'liveHls', titles: spec.titles, number: spec.number });
  const headers = { authorization };
  const channel = await api.get(`api/v1/channels/${id}`, { headers });
  expect(channel.status(), await channel.text()).toBe(200);
  const version = ((await channel.json()) as { version: number | string }).version;
  const patched = await api.patch(`api/v1/channels/${id}`, { headers, data: { version, audioLanguage: 'eng' } });
  expect(patched.status(), await patched.text()).toBe(200);
  await expect
    .poll(async () => (await api.get(`api/v1/channels/${id}/now`, { headers })).status(), { message: `now of ${spec.name}`, timeout: 60_000 })
    .toBe(200);
  return id;
}

interface Program {
  readonly id: number | string;
  readonly title: string;
  readonly startsAt: string;
  readonly endsAt: string;
}

async function programAt(api: APIRequestContext, authorization: string, channelId: string, at: string): Promise<Program> {
  const now = await api.get(`api/v1/channels/${channelId}/now?at=${encodeURIComponent(at)}`, { headers: { authorization } });
  expect(now.status(), await now.text()).toBe(200);
  return ((await now.json()) as { program: Program }).program;
}

const root = (page: Page) => page.locator('.livetv-player');
/** The control bar; `.player-big-play` carries the same play/pause name, so buttons are picked inside the bar. */
const bar = (page: Page) => root(page).locator('.player-bar');
const barButton = (page: Page, name: string) => bar(page).getByRole('button', { name, exact: true });

/** Only inside `expect.poll`: throws while the page has no shown time. */
async function shownAtMs(page: Page): Promise<number> {
  const shown = await root(page).getAttribute('data-shown-at');
  if (shown === null) throw new Error('data-shown-at missing');
  return Date.parse(shown);
}

interface ShownSample {
  readonly shownAt: number;
  readonly sampledAt: number;
}

/**
 * The page writes its measurement every 250 ms and leaves `data-shown-at` out while nothing is on screen (a stream
 * loads), so a read right after a state change can see the sample from before it. Waits for a sample with a shown
 * time taken after `afterSampledAt`; both values come from one read, so they belong to the same sample.
 */
async function shownSample(page: Page, message: string, afterSampledAt = Number.NEGATIVE_INFINITY): Promise<ShownSample> {
  const found: { sample: ShownSample | null } = { sample: null };
  await expect
    .poll(
      async () => {
        const [shown, sampled] = await root(page).evaluate((e) => [e.getAttribute('data-shown-at'), e.getAttribute('data-sampled-at')]);
        const sample = shown === null || sampled === null ? null : { shownAt: Date.parse(shown), sampledAt: Date.parse(sampled) };
        found.sample = sample !== null && sample.sampledAt > afterSampledAt ? sample : null;
        return found.sample !== null;
      },
      { message, intervals: [100], timeout: 5000 },
    )
    .toBe(true);
  if (found.sample === null) throw new Error(message);
  return found.sample;
}

/** Waits until the frame on screen lies at or after `atMs` (program date-time). */
async function waitShownPast(page: Page, atMs: number, timeout: number, message: string) {
  await expect.poll(async () => (await shownAtMs(page)) - atMs, { message, intervals: [250], timeout }).toBeGreaterThanOrEqual(0);
}

interface Setup {
  readonly authorization: string;
  readonly libraryId: string;
}

async function prepare(page: Page, testInfo: TestInfo, titles: readonly string[]): Promise<Setup> {
  // At run time, not at file level: the setup project generates the media after the files were collected.
  test.skip(!livetvMediaReady(), 'no test media (ffmpeg missing, e2e/make-media.sh)');
  const { libraryId } = readLivetvSetup(testInfo);
  const authorization = await signInForToken(page, livetvAdmin.name, livetvAdmin.password);
  const present = await libraryTitles(page.request, authorization, libraryId);
  const missing = titles.filter((t) => !present.includes(t));
  test.skip(missing.length > 0, `test media missing (${missing.join(', ')}; make-media.sh needs libx264)`);
  return { authorization, libraryId };
}

async function openChannel(page: Page, id: string) {
  await page.goto(`livetv/${id}`);
  await expect(root(page)).toHaveAttribute('data-page-state', 'playing', { timeout: 30_000 });
  await expect(root(page)).toHaveAttribute('data-first-frame-at', /.+/, { timeout: 60_000 });
}

/** Leaves through the page's `pagehide` (keepalive leave), so the run keeps no stale viewer. */
async function leave(page: Page) {
  await page.goto('about:blank');
}

test('live HLS: tune-in within 1 s of the planned position', async ({ page }, testInfo) => {
  test.setTimeout(150_000);
  const spec = boundaryChannel(testInfo);
  const { authorization, libraryId } = await prepare(page, testInfo, spec.titles);
  const id = await liveChannel(page.request, authorization, libraryId, spec);

  await page.goto(`livetv/${id}`);
  const cold = await coldStartMs(page);
  const { samples, worstMs } = await expectShownNearPlanned(page, { toleranceMs: 1000, fromMs: 2000, toMs: 5000 });
  testInfo.annotations.push({ type: 'coldStartMs', description: String(cold) }, { type: 'worstMs', description: `${String(worstMs)} (${String(samples)} samples)` });
  await expect(root(page)).toHaveAttribute('data-engine-state', 'playing');
  await leave(page);
});

/**
 * Records the `<video>` events with `currentTime`, every write of `currentTime` with the position before it (a seeking
 * event alone does not show how far it moved) and its app stack frames, a tick on every call of a 100 ms interval and,
 * while something is shown, a media sample (media events do not bubble). Origins are named in the test process.
 */
async function recordMedia(page: Page) {
  await page.addInitScript(() => {
    const recording: { events: MediaEvent[]; writes: RawWrite[]; samples: MediaSample[]; ticks: number[] } = { events: [], writes: [], samples: [], ticks: [] };
    (window as unknown as { liveRecording: RawRecording }).liveRecording = recording;
    for (const type of ['playing', 'waiting', 'seeking', 'seeked']) {
      document.addEventListener(
        type,
        (event) => {
          if (event.target instanceof HTMLVideoElement) recording.events.push({ type, wall: Date.now(), currentTime: event.target.currentTime });
        },
        true,
      );
    }
    const appFrames = () => {
      const frames: string[] = [];
      for (const match of (new Error().stack ?? '').matchAll(/(https?:\/\/[^\s()]+?):(\d+):(\d+)/g)) {
        if (!match[1].startsWith(location.origin)) continue;
        frames.push(`${match[1].slice(location.origin.length)}:${match[2]}:${match[3]}`);
        if (frames.length === 3) break;
      }
      return frames;
    };
    const property: { get?: (this: HTMLMediaElement) => number; set?: (this: HTMLMediaElement, value: number) => void; enumerable?: boolean } | undefined =
      Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype, 'currentTime');
    const get = property?.get;
    const set = property?.set;
    if (property !== undefined && get !== undefined && set !== undefined) {
      Object.defineProperty(HTMLMediaElement.prototype, 'currentTime', {
        configurable: true,
        enumerable: property.enumerable ?? true,
        get(this: HTMLMediaElement) {
          return get.call(this);
        },
        set(this: HTMLMediaElement, value: number) {
          const from = get.call(this);
          set.call(this, value);
          if (this instanceof HTMLVideoElement) recording.writes.push({ wall: Date.now(), from, to: value, frames: appFrames() });
        },
      });
    }
    window.setInterval(() => {
      recording.ticks.push(Date.now());
      const video = document.querySelector<HTMLVideoElement>('.livetv-player video');
      const shown = document.querySelector('.livetv-player')?.getAttribute('data-shown-at');
      if (video === null || shown === null || shown === undefined) return;
      recording.samples.push({ wall: Date.now(), currentTime: video.currentTime, shownAt: Date.parse(shown) });
    }, 100);
  });
}

/** A write as the page records it; the stack frames are only regex matches, so the origin is named here. */
type RawWrite = Omit<CurrentTimeWrite, 'origin'>;
type RawRecording = Omit<Recording, 'writes'> & { readonly writes: readonly RawWrite[] };

async function readRecording(page: Page): Promise<Recording> {
  const raw = await page.evaluate(() => (window as unknown as { liveRecording: RawRecording }).liveRecording);
  return { ...raw, writes: raw.writes.map((w) => ({ ...w, origin: writeOrigin(w.frames) })) };
}

/** Walls relative to `wallBaseMs` and `currentTime` in whole ms keep the file small. */
function compactRecording(recording: Recording, wallBaseMs: number) {
  const ms = (seconds: number) => Math.round(seconds * 1000) / 1000;
  return {
    events: recording.events.map((e) => ({ ...e, wall: e.wall - wallBaseMs, currentTime: ms(e.currentTime) })),
    writes: recording.writes.map((w) => ({ ...w, wall: w.wall - wallBaseMs })),
    samples: recording.samples.map((s) => ({ wall: s.wall - wallBaseMs, currentTime: ms(s.currentTime), shownAt: s.shownAt })),
    ticks: recording.ticks.map((t) => t - wallBaseMs),
  };
}

interface RecordingFile {
  readonly wallBaseMs: number;
  readonly clock: readonly number[];
  readonly programs: readonly Program[];
  readonly judgment: Judgment | null;
}

/**
 * Attaches `recording.json` by path (a `body` attachment never reaches the disk in CI). The page may be closed or hung
 * after an earlier failure: the recording is then left out instead of masking that failure.
 */
async function attachRecording(page: Page, testInfo: TestInfo, file: RecordingFile): Promise<Recording | null> {
  const recording = page.isClosed() ? null : await readRecording(page).catch((e: unknown) => {
    console.log(`e2e boundary: recording not readable (${String(e)})`);
    return null;
  });
  const content = {
    wallBaseMs: file.wallBaseMs,
    recording: recording === null ? null : compactRecording(recording, file.wallBaseMs),
    clock: file.clock.map((t) => t - file.wallBaseMs),
    programs: file.programs,
    judgment: file.judgment,
  };
  const folder = await mkdtemp(join(tmpdir(), 'snugshelf-live-recording-'));
  try {
    const path = join(folder, 'recording.json');
    await writeFile(path, JSON.stringify(content));
    await testInfo.attach('recording.json', { path, contentType: 'application/json' });
  } finally {
    await rm(folder, { recursive: true, force: true });
  }
  return recording;
}

test('live HLS: three program boundaries with different sources without a stall', async ({ page }, testInfo) => {
  const timeoutMs = 300_000;
  test.setTimeout(timeoutMs);
  // Waits end this much before the test timeout, so the finally block still reads the recording from a live page.
  const deadline = Date.now() + timeoutMs - 30_000;
  const spec = boundaryChannel(testInfo);
  const { authorization, libraryId } = await prepare(page, testInfo, spec.titles);
  const id = await liveChannel(page.request, authorization, libraryId, spec);

  await recordMedia(page);
  const clock: number[] = [];
  const programs: Program[] = [];
  let judgment: Judgment | null = null;
  let completed = false;
  let attachError: Error | null = null;
  const wallBaseMs = Date.now();
  const clockTimer = setInterval(() => clock.push(Date.now()), 100);
  try {
    await openChannel(page, id);
    const firstShown = new Date((await shownSample(page, 'a sample with the shown time after tune-in')).shownAt).toISOString();
    programs.push(await programAt(page.request, authorization, id, firstShown));
    for (let i = 0; i < 3; i++) programs.push(await programAt(page.request, authorization, id, programs[i].endsAt));
    const titles = programs.map((p) => p.title);
    for (let i = 0; i < 3; i++) expect(titles[i + 1], `sources around boundary ${String(i + 1)} (${titles.join(', ')})`).not.toBe(titles[i]);
    const boundaries: Boundary[] = programs.slice(0, 3).map((p, i) => ({ at: Date.parse(p.endsAt), from: titles[i], to: titles[i + 1] }));
    const thirdEnd = boundaries[2].at;
    const aheadMs = thirdEnd - Date.parse(firstShown);
    if (aheadMs > 240_000) throw new Error(`the third program end lies ${String(Math.round(aheadMs / 1000))} s ahead (more than 240 s): ${titles.join(', ')}`);

    await waitShownPast(page, thirdEnd + 3000, Math.max(1000, Math.min(aheadMs + 60_000, deadline - Date.now())), 'shown past the third program end');
    // The recorder samples every 100 ms: wait for its first sample past the end, not only for the attribute.
    await expect
      .poll(async () => (await readRecording(page)).samples.some((s) => s.shownAt >= thirdEnd + 2000), { message: 'recorded past the third end', timeout: 5000 })
      .toBe(true);
    const recording = await readRecording(page);
    testInfo.annotations.push({ type: 'boundaries', description: `${titles.join(' > ')}, third end ${String(Math.round(aheadMs / 1000))} s ahead` });
    const firstPlaying = recording.events.find((e) => e.type === 'playing')?.wall ?? Number.POSITIVE_INFINITY;
    const nudges = recording.writes.filter((w) => w.wall >= firstPlaying && Math.abs(w.to - w.from) <= correctionMinSeconds);
    if (nudges.length > 0) {
      testInfo.annotations.push({ type: 'nudges', description: nudges.map((s) => `${new Date(s.wall).toISOString()} at ${s.from.toFixed(6)}`).join(', ') });
    }
    judgment = judgeBoundaries({ recording, boundaries, clock: [...clock] }, { ci: process.env.CI !== undefined && process.env.CI !== '' });
    completed = true;
  } finally {
    clearInterval(clockTimer);
    try {
      const recording = await attachRecording(page, testInfo, { wallBaseMs, clock, programs, judgment });
      if (!completed) {
        const freezes = recording === null ? 'unknown (no recording)' : hostFreezes(recording, clock).map(describeFreeze).join(', ') || 'none';
        console.log(`e2e boundary: ${testInfo.project.name}: no judgment, failed before the third boundary; freezes ${freezes}`);
      }
    } catch (error) {
      attachError = error instanceof Error ? error : new Error(String(error));
      if (!completed) console.log(`e2e boundary: recording.json not attached (${String(error)})`);
    }
  }
  if (attachError !== null) throw attachError;

  console.log(`e2e boundary: ${testInfo.project.name}: ${judgment.summary}`);
  const failing = judgment.checks.filter((c) => !c.ok);
  if (judgment.verdict === 'environment-freeze') {
    const detail = `freezes ${judgment.freezes.map(describeFreeze).join(', ')}; failed checks: ${failing.map((c) => c.message).join('; ')}`;
    testInfo.annotations.push({ type: 'environment-freeze', description: detail });
    console.log(`e2e environment: ${testInfo.project.name}: ${testInfo.title}: ${detail}`);
    test.skip(true, `host freeze (D144): ${detail}`);
  }
  if (judgment.verdict === 'fail') {
    const freezes = judgment.freezes.length === 0 ? 'none' : judgment.freezes.map(describeFreeze).join(', ');
    throw new Error(`${failing.map((c) => c.message).join('\n')}\nfreezes: ${freezes}`);
  }
  await leave(page);
});

/**
 * Like `expectShownNearPlanned`, but from now: the page keeps the first frame of its round, so a later load (back to
 * live) is measured from the moment it reached `playing`.
 */
async function expectNearPlannedFromNow(page: Page, options: { readonly toleranceMs: number; readonly fromMs: number; readonly toMs: number }): Promise<number> {
  const start = Date.now();
  const deviations: number[] = [];
  let last: string | null = null;
  await expect
    .poll(
      async () => {
        const [shownAt, sampledAt] = await root(page).evaluate((e) => [e.getAttribute('data-shown-at'), e.getAttribute('data-sampled-at')]);
        const since = Date.now() - start;
        if (shownAt !== null && sampledAt !== null && sampledAt !== last && since >= options.fromMs && since <= options.toMs) {
          deviations.push(Math.abs(Date.parse(shownAt) - Date.parse(sampledAt)));
        }
        last = sampledAt ?? null;
        return since;
      },
      { message: 'samples until toMs', intervals: [200], timeout: options.toMs + 30_000 },
    )
    .toBeGreaterThan(options.toMs);
  expect(deviations.length, 'samples between fromMs and toMs').toBeGreaterThan(0);
  expect(deviations.filter((d) => d > options.toleranceMs)).toEqual([]);
  return Math.max(...deviations);
}

test('live HLS: pause beyond the window, timeshift and back to live', async ({ page }, testInfo) => {
  test.setTimeout(300_000);
  const spec = boundaryChannel(testInfo);
  const { authorization, libraryId } = await prepare(page, testInfo, spec.titles);
  const id = await liveChannel(page.request, authorization, libraryId, spec);
  await openChannel(page, id);

  // Pause just after a program start, so the paused position stays inside the last content program (D-7).
  const tunedIn = await shownSample(page, 'a sample with the shown time after tune-in');
  const current = await programAt(page.request, authorization, id, new Date(tunedIn.shownAt).toISOString());
  await waitShownPast(page, Date.parse(current.endsAt) + 1000, 180_000, 'shown past the next program start');
  await barButton(page, 'Pause').click();
  await expect(root(page)).toHaveAttribute('data-engine-state', 'paused');

  const beyondWindowMs = (windowSegments + 1) * segmentSeconds * 1000;
  const pausedSince = Date.now();
  await expect.poll(() => Date.now() - pausedSince, { intervals: [1000], timeout: beyondWindowMs + 10_000 }).toBeGreaterThanOrEqual(beyondWindowMs);

  await barButton(page, 'Play').click();
  await expect(root(page)).toHaveAttribute('data-engine-state', 'timeshift', { timeout: 30_000 });
  await expect(barButton(page, 'Back to live')).toBeVisible();
  const atFlip = Date.parse((await root(page).getAttribute('data-sampled-at')) ?? '');
  const inTimeshift = await shownSample(page, 'a sample with the shown time in timeshift', Number.isNaN(atFlip) ? Number.NEGATIVE_INFINITY : atFlip);
  expect(inTimeshift.sampledAt - inTimeshift.shownAt, 'timeshift plays behind live').toBeGreaterThan(beyondWindowMs - 5000);

  await barButton(page, 'Back to live').click();
  await expect(root(page)).toHaveAttribute('data-engine-state', 'playing', { timeout: 30_000 });
  const worstMs = await expectNearPlannedFromNow(page, { toleranceMs: 1000, fromMs: 2000, toMs: 5000 });
  testInfo.annotations.push({ type: 'backToLiveWorstMs', description: String(worstMs) });
  await leave(page);
});

/** "Back to live" in the bar, then playing again within 1 s of the planned position 2 to 5 s later. */
async function backToLive(page: Page): Promise<number> {
  await barButton(page, 'Back to live').click();
  await expect(root(page)).toHaveAttribute('data-engine-state', 'playing', { timeout: 30_000 });
  await expect(barButton(page, 'Back to live')).toHaveCount(0);
  return expectNearPlannedFromNow(page, { toleranceMs: 1000, fromMs: 2000, toMs: 5000 });
}

test('live HLS: programs list, in-place seek and back to live, axe while playing', async ({ page }, testInfo) => {
  test.setTimeout(180_000);
  const spec = boundaryChannel(testInfo);
  const { authorization, libraryId } = await prepare(page, testInfo, spec.titles);
  const id = await liveChannel(page.request, authorization, libraryId, spec);
  await openChannel(page, id);
  await expect(root(page)).toHaveAttribute('data-engine-state', 'playing', { timeout: 30_000 });
  const seek = root(page).locator('.player-seek');
  await expect(seek).toHaveAttribute('aria-valuetext', /^Live, \d/);
  await expect(barButton(page, 'Back to live')).toHaveCount(0);

  // Page view: the programs button focuses the card; the running program is current there.
  const programsCard = root(page).locator('aside.player-queue-card[aria-label="List: Programs"]');
  await barButton(page, 'Programs').click();
  await expect(programsCard).toBeFocused();
  await expect(root(page).locator('.player-stage .player-queue')).toHaveCount(0);
  await expect(programsCard.getByRole('button', { name: 'From the start' })).toBeVisible();
  await expect(async () => {
    const shown = await shownSample(page, 'a sample with the shown time');
    const running = await programAt(page.request, authorization, id, new Date(shown.shownAt).toISOString());
    await expect(programsCard.locator('li[aria-current="true"] .player-queue-title')).toContainText(running.title, { timeout: 1000 });
  }).toPass({ timeout: 20_000 });

  // Window view: the button opens the list inside the stage, Esc closes it.
  await barButton(page, 'Browser window').click();
  await expect(page.locator('html')).toHaveClass(/player-window-open/);
  await barButton(page, 'Programs').click();
  const programs = root(page).locator('.player-stage').getByRole('region', { name: 'List: Programs' });
  await expect(programs).toBeVisible();
  await expect(programs.getByRole('button', { name: 'From the start' })).toBeVisible();
  await expect(programs.locator('li[aria-current="true"]')).toHaveCount(1);
  await expectNoAxeViolations(page);
  await page.keyboard.press('Escape');
  await expect(programs).toHaveCount(0);
  await expect(page.locator('html')).toHaveClass(/player-window-open/);
  await barButton(page, 'In page').click();
  await expect(page.locator('html')).not.toHaveClass(/player-window-open/);
  await expectNoAxeViolations(page);
  // The smaller page-view stage left the pointer outside; the faded controls take no clicks until it moves in.
  await root(page).locator('.player-stage').hover();

  // 10 s back stays inside the live stream's window (its start lies 12 to 23 s behind live): no shift stream.
  const shiftRequests: string[] = [];
  page.on('request', (r) => {
    if (r.method() === 'POST' && r.url().endsWith('/timeshift')) shiftRequests.push(r.url());
  });
  await barButton(page, 'Back 10 seconds').click();
  await expect(root(page)).toHaveAttribute('data-engine-state', 'timeshift', { timeout: 30_000 });
  await expect(seek).toHaveAttribute('aria-valuetext', /^\d+:\d\d behind live$/);
  await expect(root(page).locator('.player-time')).toHaveText(/^-\d+:\d\d$/);
  const atFlip = Date.parse((await root(page).getAttribute('data-sampled-at')) ?? '');
  const behind = await shownSample(page, 'a sample after the in-place seek', Number.isNaN(atFlip) ? Number.NEGATIVE_INFINITY : atFlip);
  expect(behind.sampledAt - behind.shownAt, 'the in-place seek plays behind live').toBeGreaterThan(1000);
  expect(shiftRequests, 'an in-place seek asks the server for no shift stream').toEqual([]);

  const worstMs = await backToLive(page);
  await expect(seek).toHaveAttribute('aria-valuetext', /^Live, \d/);
  testInfo.annotations.push({ type: 'inPlaceBackToLiveWorstMs', description: String(worstMs) });
  await leave(page);
});

const transcodeTitle = 'Transcode Probe';

test('live HLS: a seek to the program start opens a shift stream', async ({ page }, testInfo) => {
  test.skip(testInfo.project.name !== 'prefix-livetv', 'only the Chromium prefix run plays the 120 s Transcode Probe, the one program longer than the live window');
  test.setTimeout(480_000);
  const spec = boundaryChannel(testInfo);
  const { authorization, libraryId } = await prepare(page, testInfo, spec.titles);
  const id = await liveChannel(page.request, authorization, libraryId, spec);
  await openChannel(page, id);

  // The seek target (the program start) must lie before the live stream's window: one window plus a segment into it.
  const intoMs = (windowSegments + 1) * segmentSeconds * 1000;
  const tunedIn = await shownSample(page, 'a sample with the shown time after tune-in');
  let program = await programAt(page.request, authorization, id, new Date(tunedIn.shownAt).toISOString());
  const roomy = (p: Program) => p.title === transcodeTitle && Date.parse(p.endsAt) - Math.max(tunedIn.shownAt, Date.parse(p.startsAt) + intoMs) > 30_000;
  for (let i = 0; i < 6 && !roomy(program); i++) program = await programAt(page.request, authorization, id, program.endsAt);
  expect(roomy(program), `a ${transcodeTitle} program with room after ${String(intoMs / 1000)} s (found ${program.title})`).toBe(true);
  const target = Math.max(tunedIn.shownAt, Date.parse(program.startsAt) + intoMs);
  await waitShownPast(page, target, target - tunedIn.shownAt + 60_000, `shown ${String(intoMs / 1000)} s into ${transcodeTitle}`);
  await expect(root(page).locator('.livetv-chrome')).toHaveAttribute('data-program-id', String(program.id));

  // The body is read in a route: `response.request().postDataJSON()` came back null in Chromium (2 of 3 runs, 2026-12-05).
  const shiftBodies: { at: string }[] = [];
  await page.route('**/timeshift', async (route) => {
    if (route.request().method() === 'POST') shiftBodies.push(route.request().postDataJSON() as { at: string });
    await route.fallback();
  });
  const posted = page.waitForResponse((r) => r.request().method() === 'POST' && r.url().endsWith('/timeshift'));
  const seek = root(page).locator('.player-seek');
  await seek.focus();
  await seek.press('Home');
  const response = await posted;
  expect(response.status(), await response.text()).toBeLessThan(300);
  expect(shiftBodies, 'one timeshift start').toHaveLength(1);
  const at = Date.parse(shiftBodies[0]?.at ?? '');
  expect(at, 'the shift starts at or before the program start').toBeLessThanOrEqual(Date.parse(program.startsAt) + 1000);
  await expect(root(page)).toHaveAttribute('data-engine-state', 'timeshift', { timeout: 30_000 });
  const shiftedAt = Date.parse((await root(page).getAttribute('data-sampled-at')) ?? '');
  const inShift = await shownSample(page, 'a sample from the shift stream', Number.isNaN(shiftedAt) ? Number.NEGATIVE_INFINITY : shiftedAt);
  expect(inShift.sampledAt - inShift.shownAt, 'the shift stream plays behind live').toBeGreaterThan(intoMs - 5000);

  const worstMs = await backToLive(page);
  testInfo.annotations.push({ type: 'shiftBackToLiveWorstMs', description: String(worstMs) });
  await leave(page);
});

test('live HLS: deleting the channel while playing shows gone', async ({ page }, testInfo) => {
  test.setTimeout(150_000);
  const { authorization, libraryId } = await prepare(page, testInfo, ['Direct Probe']);
  const spec: ChannelSpec = { name: `Live HLS gone ${testInfo.project.name}`, titles: ['Direct Probe'], number: channelNumber(testInfo, channelIndex.gone) };
  const id = await liveChannel(page.request, authorization, libraryId, spec);
  await openChannel(page, id);

  const deleted = await page.request.delete(`api/v1/channels/${id}`, { headers: { authorization } });
  expect(deleted.status(), await deleted.text()).toBe(204);
  await expect(root(page)).toHaveAttribute('data-page-state', 'gone', { timeout: segmentSeconds * 3 * 1000 });
  await expect(root(page).getByRole('alert')).toHaveText('This channel is gone or you cannot see it any more.');
});
