import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { expect, type APIRequestContext, type Page, type TestInfo } from '@playwright/test';

/**
 * Helpers of the Live TV E2E projects (M6 wave 0d): `<run>-livetv-setup` (`livetv.setup.ts`) creates
 * one library over real media and the admin `livetv-admin`, the specs of `<run>-livetv` and `<run>-livetv-webkit` only
 * create channels over that library. Measurement attributes: `web/src/pages/livetv-player.tsx`.
 */
export const livetvAdmin = { name: 'livetv-admin', password: 'livetv admin password 1' };

/** ffmpeg for `make-media.sh`: `E2E_FFMPEG`, else jellyfin-ffmpeg, else `ffmpeg` from the PATH. */
export function e2eFfmpeg(): string {
  const jellyfin = '/usr/lib/jellyfin-ffmpeg/ffmpeg';
  return process.env.E2E_FFMPEG ?? (existsSync(jellyfin) ? jellyfin : 'ffmpeg');
}

/**
 * Media folder of the livetv projects: a sibling of `E2E_MEDIA_PATH` (below or above it a library would get
 * `library.folder_overlap`). CI generates it in the app container next to `/media`.
 */
export function livetvMediaFolder(mediaPath = process.env.E2E_MEDIA_PATH ?? ''): string {
  return `${mediaPath.replace(/\/+$/, '')}-livetv`;
}

/** The pipeline generates the media in the app container (`E2E_MEDIA_GENERATED=1`), the runner cannot see them. */
export const livetvMediaInCi = process.env.E2E_MEDIA_GENERATED === '1';

/** True when the real media of the livetv projects exist (locally only with ffmpeg); the specs skip otherwise. */
export function livetvMediaReady(): boolean {
  return livetvMediaInCi || existsSync(join(livetvMediaFolder(), 'Direct Probe (2021)'));
}

export interface LivetvSetup {
  readonly libraryId: string;
}

function setupFile(testInfo: TestInfo): string {
  const run = testInfo.project.name.split('-')[0] ?? testInfo.project.name;
  return join(process.env.E2E_RESULTS_DIR ?? 'e2e-results', `livetv-setup-${run}.json`);
}

/** Written by `<run>-livetv-setup`, one file per run (`prefix`, `lan`) in the results folder. */
export function writeLivetvSetup(testInfo: TestInfo, setup: LivetvSetup) {
  const file = setupFile(testInfo);
  mkdirSync(join(file, '..'), { recursive: true });
  writeFileSync(file, JSON.stringify(setup));
}

export function readLivetvSetup(testInfo: TestInfo): LivetvSetup {
  const file = setupFile(testInfo);
  if (!existsSync(file)) throw new Error(`${file} missing: the project ${testInfo.project.name} depends on <run>-livetv-setup`);
  return JSON.parse(readFileSync(file, 'utf8')) as LivetvSetup;
}

const allDays = ['sunday', 'monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday'] as const;

/**
 * Creates a private channel of the caller with one all-day block that plays the movies of `libraryId` in turn
 * (`titles` narrows them), and waits until `now` answers 200. `authorization` = `Bearer ...` of `livetvAdmin`. `number`
 * picks the channel number (wave 2 specs use their reserved range); a taken number throws.
 */
export async function createChannel(
  api: APIRequestContext,
  authorization: string,
  options: {
    readonly name: string;
    readonly libraryId: string;
    readonly playback: 'default' | 'clientStitching' | 'liveHls';
    readonly titles?: readonly string[];
    readonly number?: number;
  },
): Promise<string> {
  const headers = { authorization };
  const list = await api.get(`api/v1/items?libraryId=${options.libraryId}&kind=movie`, { headers });
  expect(list.status(), await list.text()).toBe(200);
  const movies = ((await list.json()) as { items: { id: string; title: string }[] }).items.filter(
    (m) => options.titles === undefined || options.titles.includes(m.title),
  );
  expect(movies.length, `movies of ${options.libraryId} for ${options.name}`).toBeGreaterThan(0);

  const created = await api.post('api/v1/channels', {
    headers,
    data: {
      name: options.name,
      visibility: 'private',
      playback: options.playback,
      profileKey: '1080p',
      subtitleRule: 'off',
      ...(options.number === undefined ? {} : { number: options.number }),
    },
  });
  if (created.status() === 409) {
    const code = ((await created.json()) as { code?: string }).code;
    if (code === 'channel.number_taken') throw new Error(`channel number ${String(options.number ?? 'next free')} is taken (${options.name})`);
  }
  expect(created.status(), await created.text()).toBe(201);
  const id = ((await created.json()) as { id: string }).id;

  const schedule = await api.get(`api/v1/channels/${id}/schedule`, { headers });
  expect(schedule.status(), await schedule.text()).toBe(200);
  const version = ((await schedule.json()) as { version: number | string }).version;
  const entries = movies.map((m) => ({
    id: null,
    sourceKind: 'movie',
    sourceItemId: m.id,
    sourcePlaylistId: null,
    order: 'chronological',
    playMode: 'one',
    count: null,
    durationMinutes: null,
    fixedStartLocal: null,
    minRepeatDistance: null,
    customTitle: null,
    keepMultiPartTogether: false,
  }));
  const replaced = await api.put(`api/v1/channels/${id}/schedule`, {
    headers,
    data: { version, fillers: [], blocks: [{ id: null, name: null, days: allDays, startLocal: '00:00', entries, fillers: [] }] },
  });
  expect(replaced.status(), await replaced.text()).toBe(200);

  await expect
    .poll(async () => (await api.get(`api/v1/channels/${id}/now`, { headers })).status(), { message: `now of ${options.name}`, timeout: 60_000 })
    .toBe(200);
  return id;
}

const root = (page: Page) => page.locator('.livetv-player');

interface Sample {
  readonly shownAt: string | null;
  readonly sampledAt: string | null;
  readonly firstFrameAt: string | null;
}

/**
 * Exit criterion of the live modes: for every sample taken between `fromMs` and `toMs` after the first frame,
 * |`data-shown-at` - `data-sampled-at`| <= `toleranceMs` (both on the server clock). Polls the attribute group until a
 * sample after `toMs` arrives; returns the number of checked samples and the largest deviation.
 */
export async function expectShownNearPlanned(
  page: Page,
  options: { readonly toleranceMs: number; readonly fromMs: number; readonly toMs: number },
): Promise<{ readonly samples: number; readonly worstMs: number }> {
  const deviations: { readonly sinceFirstFrameMs: number; readonly deviationMs: number }[] = [];
  let lastSampledAt: string | null = null;
  await expect
    .poll(
      async () => {
        const sample = await root(page).evaluate(
          (element): Sample => ({
            shownAt: element.getAttribute('data-shown-at'),
            sampledAt: element.getAttribute('data-sampled-at'),
            firstFrameAt: element.getAttribute('data-first-frame-at'),
          }),
        );
        if (sample.sampledAt === null || sample.firstFrameAt === null) return -1;
        const since = Date.parse(sample.sampledAt) - Date.parse(sample.firstFrameAt);
        if (sample.sampledAt !== lastSampledAt && sample.shownAt !== null && since >= options.fromMs && since <= options.toMs) {
          deviations.push({ sinceFirstFrameMs: since, deviationMs: Math.abs(Date.parse(sample.shownAt) - Date.parse(sample.sampledAt)) });
        }
        lastSampledAt = sample.sampledAt;
        return since;
      },
      { message: 'samples until toMs after the first frame', intervals: [200], timeout: options.toMs + 60_000 },
    )
    .toBeGreaterThan(options.toMs);
  expect(deviations.length, 'samples between fromMs and toMs').toBeGreaterThan(0);
  expect(deviations.filter((d) => d.deviationMs > options.toleranceMs)).toEqual([]);
  return { samples: deviations.length, worstMs: Math.max(...deviations.map((d) => d.deviationMs)) };
}

/** Milliseconds from the play request to the first frame (`data-first-frame-at` - `data-play-requested-at`). */
export async function coldStartMs(page: Page): Promise<number> {
  await expect(root(page)).toHaveAttribute('data-first-frame-at', /.+/, { timeout: 60_000 });
  const [requested, first] = await root(page).evaluate((element) => [
    element.getAttribute('data-play-requested-at') ?? '',
    element.getAttribute('data-first-frame-at') ?? '',
  ]);
  return Date.parse(first) - Date.parse(requested);
}

export interface LivetvViewer {
  readonly id: string;
  readonly name: string;
  readonly password: string;
}

/** Deletes a user created by `createLivetvViewer`; an already deleted one is fine. */
export async function deleteLivetvViewer(api: APIRequestContext, authorization: string, id: string) {
  const response = await api.delete(`api/v1/users/${id}`, { headers: { authorization } });
  expect([204, 404], await response.text()).toContain(response.status());
}

/**
 * Creates the non-admin user `livetv-viewer-<project>` (invite with role `user`, redeemed through the API) who sees
 * `libraryIds`: a channel is visible to a user only with access to every library of its titles. A leftover of an
 * earlier run with the same name is deleted first. `authorization` = `Bearer ...` of `livetvAdmin`.
 */
export async function createLivetvViewer(api: APIRequestContext, authorization: string, project: string, libraryIds: readonly string[]): Promise<LivetvViewer> {
  const headers = { authorization };
  const name = `livetv-viewer-${project}`;
  const password = 'livetv viewer password 1';
  const listed = await api.get('api/v1/users', { headers });
  expect(listed.status(), await listed.text()).toBe(200);
  for (const user of ((await listed.json()) as { id: string; name: string }[]).filter((u) => u.name === name)) {
    await deleteLivetvViewer(api, authorization, user.id);
  }
  // Invite and redeem share the rate limits `api` and `auth`: after a 429 they are sent again in the next window.
  let code = '';
  await expect(async () => {
    const invite = await api.post('api/v1/users/invite', { headers, data: { role: 'user', isGuest: false, maxAge: null, libraryIds: [...libraryIds] } });
    expect(invite.status(), await invite.text()).toBe(201);
    code = ((await invite.json()) as { code: string }).code;
  }).toPass({ intervals: [5_000, 10_000, 15_000], timeout: 90_000 });
  let id = '';
  await expect(async () => {
    const redeem = await api.post('api/v1/auth/invite', { data: { code, username: name, password } });
    expect(redeem.status(), await redeem.text()).toBe(201);
    id = ((await redeem.json()) as { userId: string }).userId;
  }).toPass({ intervals: [5_000, 10_000, 15_000], timeout: 90_000 });
  return { id, name, password };
}
