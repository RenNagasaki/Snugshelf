import { expect, test, type APIRequestContext, type Page } from '@playwright/test';
import { expectNoAxeViolations, signInForToken } from './helpers';
import { coldStartMs, createChannel, expectShownNearPlanned, livetvAdmin, livetvMediaReady, readLivetvSetup } from './livetv';

/**
 * Client stitching (plan `m6-stitch` owns this file). Projects `<run>-livetv` and `<run>-livetv-webkit` over the library
 * of `<run>-livetv-setup`: tune-in and a program boundary within 1 s of the planned position (exit criterion), and
 * channel up between the spec's own adjacent channel numbers (range 9000-9099, LIVE_TV "Wave 0e additions").
 * Plan `unified-player`: the shared controls show the progress of the program instead of a seek bar, channel up sits
 * in `.player-bar`, the programs button focuses the card in page view and opens the list in window view, axe while
 * playing.
 */
test.describe.configure({ mode: 'serial' });

const numberOffsets: Readonly<Partial<Record<string, number>>> = { 'prefix-livetv': 0, 'prefix-livetv-webkit': 10, 'lan-livetv': 20, 'lan-livetv-webkit': 30 };
const titles = ['Direct Probe', 'Remux Probe'];
const tolerance = { toleranceMs: 1000, fromMs: 2000, toMs: 5000 };

/** Deletes channels of an earlier run with these names, so repeat runs (`tools/e2e-repeat.sh`) can reuse the numbers. */
async function removeChannels(api: APIRequestContext, authorization: string, names: readonly string[]) {
  const headers = { authorization };
  const list = await api.get('api/v1/channels', { headers });
  expect(list.status(), await list.text()).toBe(200);
  for (const channel of ((await list.json()) as { id: string; name: string }[]).filter((c) => names.includes(c.name))) {
    const deleted = await api.delete(`api/v1/channels/${channel.id}`, { headers });
    expect(deleted.status(), await deleted.text()).toBe(204);
  }
}

interface Sample {
  readonly programId: string | null;
  readonly shownAt: string | null;
  readonly sampledAt: string | null;
}

const sampleOf = (page: Page) =>
  page.locator('.livetv-player').evaluate(
    (element): Sample => ({
      programId: element.querySelector('.livetv-chrome')?.getAttribute('data-program-id') ?? null,
      shownAt: element.getAttribute('data-shown-at'),
      sampledAt: element.getAttribute('data-sampled-at'),
    }),
  );

/**
 * Waits for the next program boundary (`data-program-id` of the chrome changes), then checks every sample 2 to 5 s
 * after the change like `expectShownNearPlanned` does after the first frame.
 */
async function expectBoundaryNearPlanned(page: Page): Promise<{ readonly samples: number; readonly worstMs: number }> {
  const first = await sampleOf(page);
  let changedAt: number | null = null;
  await expect
    .poll(
      async () => {
        const sample = await sampleOf(page);
        if (sample.programId !== first.programId && sample.sampledAt !== null) changedAt = Date.parse(sample.sampledAt);
        return changedAt !== null;
      },
      { message: 'next program boundary', intervals: [100], timeout: 90_000 },
    )
    .toBe(true);
  const deviations: number[] = [];
  let last: string | null = null;
  await expect
    .poll(
      async () => {
        const sample = await sampleOf(page);
        if (sample.sampledAt === null || sample.shownAt === null || changedAt === null) return -1;
        const since = Date.parse(sample.sampledAt) - changedAt;
        if (sample.sampledAt !== last && since >= tolerance.fromMs && since <= tolerance.toMs) {
          deviations.push(Math.abs(Date.parse(sample.shownAt) - Date.parse(sample.sampledAt)));
        }
        last = sample.sampledAt;
        return since;
      },
      { message: 'samples until 5 s after the boundary', intervals: [200], timeout: 60_000 },
    )
    .toBeGreaterThan(tolerance.toMs);
  expect(deviations.length, 'samples 2 to 5 s after the boundary').toBeGreaterThan(0);
  expect(deviations.filter((d) => d > tolerance.toleranceMs)).toEqual([]);
  return { samples: deviations.length, worstMs: Math.max(...deviations) };
}

test('client stitching: tune-in and the next boundary within 1 s, channel up to the adjacent channel', async ({ page }, testInfo) => {
  // At run time, not at file level: the setup project generates the media after the files were collected.
  test.skip(!livetvMediaReady(), 'no test media (ffmpeg missing, e2e/make-media.sh)');
  test.setTimeout(240_000);
  const offset = numberOffsets[testInfo.project.name];
  expect(offset, `channel number offset of ${testInfo.project.name}`).toBeDefined();
  const lower = 9000 + (offset ?? 0);
  const { libraryId } = readLivetvSetup(testInfo);
  const authorization = await signInForToken(page, livetvAdmin.name, livetvAdmin.password);
  const name = (n: number) => `Stitch ${testInfo.project.name} ${String(n)}`;
  await removeChannels(page.request, authorization, [name(lower), name(lower + 1)]);
  // Higher number first: a spec running next to this one without `number` gets max + 1, which must not be lower + 1.
  const higherId = await createChannel(page.request, authorization, {
    name: name(lower + 1),
    libraryId,
    playback: 'clientStitching',
    titles,
    number: lower + 1,
  });
  const lowerId = await createChannel(page.request, authorization, { name: name(lower), libraryId, playback: 'clientStitching', titles, number: lower });

  // `createChannel` returns once `now` answers, which can still be the dead-air fallback of the empty channel.
  for (const id of [lowerId, higherId]) {
    await expect
      .poll(
        async () => {
          const now = await page.request.get(`api/v1/channels/${id}/now`, { headers: { authorization } });
          return now.ok() ? ((await now.json()) as { program: { itemId: string | null } }).program.itemId : null;
        },
        { message: `a movie program at now on ${id}`, timeout: 60_000 },
      )
      .not.toBeNull();
  }

  await page.goto(`livetv/${lowerId}`);
  const player = page.locator('.livetv-player');
  await expect(player).toHaveAttribute('data-page-state', 'playing', { timeout: 60_000 });
  const coldStart = await coldStartMs(page);
  testInfo.annotations.push({ type: 'coldStartMs', description: String(coldStart) });
  const tuneIn = await expectShownNearPlanned(page, tolerance);
  testInfo.annotations.push({ type: 'worstMs', description: `tune-in ${String(tuneIn.worstMs)} (${String(tuneIn.samples)} samples)` });

  await expect(player.locator('.player-top .livetv-badge')).toBeVisible();
  await expect(player.locator('.player-seek')).toHaveCount(0);
  await expect(player.locator('progress.player-progress')).toHaveCount(1);
  const bar = player.locator('.player-bar');
  await expect(bar.getByRole('button', { name: 'Back 10 seconds' })).toHaveCount(0);
  await expect
    .poll(async () => {
      const now = await page.request.get(`api/v1/channels/${lowerId}/now`, { headers: { authorization } });
      const title = ((await now.json()) as { program: { title: string } }).program.title;
      // The stitch engine's overlay above the picture holds now/next, outside `.livetv-chrome`.
      return (await player.locator('.stitch-overlay .livetv-nownext-now .livetv-nownext-title').textContent()) === title;
    }, { message: 'now title of the overlay equals the now API program title' })
    .toBe(true);

  const boundary = await expectBoundaryNearPlanned(page);
  testInfo.annotations.push({ type: 'worstMs', description: `boundary ${String(boundary.worstMs)} (${String(boundary.samples)} samples)` });

  // Page view: the programs button focuses the card next to the player, no overlay in the small stage.
  const programsButton = bar.getByRole('button', { name: 'Programs', exact: true });
  const programsCard = player.locator('aside.player-queue-card[aria-label="List: Programs"]');
  await programsButton.click();
  await expect(programsCard).toBeFocused();
  await expect(programsCard.locator('li[aria-current="true"]')).toHaveCount(1);
  await expect(player.locator('.player-stage .player-queue')).toHaveCount(0);

  await bar.getByRole('button', { name: 'Browser window' }).click();
  await expect(page.locator('html')).toHaveClass(/player-window-open/);
  await programsButton.click();
  const programs = player.locator('.player-stage').getByRole('region', { name: 'List: Programs' });
  await expect(programs).toBeVisible();
  await expect(programs.locator('li[aria-current="true"]')).toHaveCount(1);
  await expect(programs.getByRole('button', { name: 'From the start' })).toHaveCount(0);
  await expectNoAxeViolations(page);
  await programs.getByRole('button', { name: 'Close list' }).click();
  await expect(programs).toHaveCount(0);
  await bar.getByRole('button', { name: 'In page' }).click();
  await expect(page.locator('html')).not.toHaveClass(/player-window-open/);
  await expectNoAxeViolations(page);

  // The smaller page-view stage left the pointer outside; the faded controls take no clicks until it moves in.
  await player.locator('.player-stage').hover();

  await bar.getByRole('button', { name: 'Channel up' }).click();
  await expect(page).toHaveURL(new RegExp(`/livetv/${higherId}$`));
  await expect(page.locator(`.livetv-player[data-channel-id="${higherId}"]`)).toHaveAttribute('data-engine-state', 'playing', { timeout: 60_000 });
});
