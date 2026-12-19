import { expect, test, type APIRequestContext, type Browser, type BrowserContext, type Page } from '@playwright/test';
import { openAdmin, saved, signInForToken } from './helpers';
import { createLivetvViewer, deleteLivetvViewer, livetvAdmin, livetvMediaReady, readLivetvSetup, type LivetvViewer } from './livetv';

/**
 * Channel management, schedule and filler editor, guide (plan `m6-web` owns this file). Projects `<run>-livetv` and
 * `<run>-livetv-webkit` over the library of `<run>-livetv-setup`. Channels only through the UI form, numbers from the
 * range 7000 to 7099 reserved for `m6-web`, offset per project.
 */
test.describe.configure({ mode: 'serial' });

const numberOffsets: Partial<Readonly<Record<string, number>>> = {
  'prefix-livetv': 7000,
  'prefix-livetv-webkit': 7010,
  'lan-livetv': 7020,
  'lan-livetv-webkit': 7030,
};

function channelNumber(project: string, index: number): number {
  const offset = numberOffsets[project];
  if (offset === undefined) throw new Error(`no channel number range for the project ${project}`);
  return offset + index;
}

interface Run {
  readonly context: BrowserContext;
  readonly page: Page;
  readonly authorization: string;
  readonly libraryId: string;
  readonly channelName: string;
  readonly viewerChannelName: string;
  readonly presetName: string;
  readonly number: number;
  readonly viewerNumber: number;
  readonly movies: readonly { readonly id: string; readonly title: string }[];
  storedCreators: string | null;
  channelId: string | null;
  viewer: LivetvViewer | null;
}

let run: Run | null = null;

function current(): Run {
  if (run === null) throw new Error('beforeAll did not sign in');
  return run;
}

async function signedInRun(browser: Browser, project: string, libraryId: string): Promise<Run> {
  const context = await browser.newContext();
  const page = await context.newPage();
  const authorization = await signInForToken(page, livetvAdmin.name, livetvAdmin.password);
  const list = await page.request.get(`api/v1/items?libraryId=${libraryId}&kind=movie`, { headers: { authorization } });
  expect(list.status(), await list.text()).toBe(200);
  const movies = ((await list.json()) as { items: { id: string; title: string }[] }).items;
  expect(movies.length, `movies of the setup library ${libraryId}`).toBeGreaterThan(0);
  return {
    context,
    page,
    authorization,
    libraryId,
    channelName: `Web channel ${project}`,
    viewerChannelName: `Public web channel ${project}`,
    presetName: `Bumper preset ${project}`,
    number: channelNumber(project, 0),
    viewerNumber: channelNumber(project, 1),
    movies,
    storedCreators: null,
    channelId: null,
    viewer: null,
  };
}

/** The sidebar entry "Live TV" opens the guide (D150). */
async function openGuide(page: Page) {
  await page.goto('');
  await page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: 'Live TV', exact: true }).click();
  await expect(page.locator('[data-page="livetv-guide"]')).toBeVisible();
}

async function openLiveTv(page: Page) {
  await openGuide(page);
  await page.getByRole('link', { name: 'Channel list', exact: true }).click();
  await expect(page.locator('[data-page="livetv-list"]')).toBeVisible();
}

async function openManagement(page: Page) {
  await openGuide(page);
  await page.locator('[data-page="livetv-guide"]').getByRole('link', { name: 'Manage channels', exact: true }).click();
  await expect(page.locator('[data-page="livetv-manage"]')).toBeVisible();
}

/** Fills and submits the new channel form (client stitching, first profile) and returns the created channel. */
async function createThroughForm(page: Page, name: string, number: number, visibility: 'private' | 'allUsers') {
  const form = page.locator('[data-page="livetv-channel-new"]');
  await form.getByLabel('Name', { exact: true }).fill(name);
  await form.getByLabel('Channel number', { exact: true }).fill(String(number));
  await form.getByLabel('Who sees the channel').selectOption(visibility);
  await form.getByLabel('Playback', { exact: true }).selectOption('clientStitching');
  await form.getByLabel('Quality profile', { exact: true }).selectOption({ index: 0 });
  const created = page.waitForResponse((r) => r.request().method() === 'POST' && /\/api\/v1\/channels$/.test(new URL(r.url()).pathname));
  await form.getByRole('button', { name: 'Create channel' }).click();
  const response = await created;
  // A taken number in the reserved range is a real failure, not something to retry around.
  expect(response.status(), `${String(number)}: ${await response.text()}`).toBe(201);
  const view = (await response.json()) as { id: string; number: number | string; visibility: string; playback: string };
  await expect(page).toHaveURL(new RegExp(`/livetv/channels/${view.id}/schedule$`));
  await expect(page.locator('[data-page="livetv-schedule"]')).toBeVisible();
  return view;
}

/** In the open schedule editor: one block for every day with `title` picked through the search, saved. */
async function saveMovieBlock(page: Page, title: string) {
  await page.getByRole('button', { name: 'Add block', exact: true }).click();
  const block = page.getByRole('group', { name: 'Block 1', exact: true });
  await block.getByRole('button', { name: 'Add slot', exact: true }).click();
  const slot = block.getByRole('group', { name: /^Slot 1/ });
  await slot.getByRole('button', { name: 'Choose source', exact: true }).click();
  await slot.getByRole('searchbox', { name: 'Search for a title' }).fill(title);
  await slot.getByRole('button', { name: `Choose ${title}`, exact: true }).first().click();
  await expect(slot.locator('.livetv-source-title')).toHaveText(title);
  await saved(page, () => page.getByRole('button', { name: 'Save schedule', exact: true }).click());
  await expect(page.getByText(/^The schedule is saved\./)).toBeVisible();
}

/** Waits until the channel's `now` answers 200: the job has materialized programs, so a fresh guide read lists them. */
async function waitForPrograms(api: APIRequestContext, authorization: string, channelId: string) {
  await expect
    .poll(async () => (await api.get(`api/v1/channels/${channelId}/now`, { headers: { authorization } })).status(), { message: `now of ${channelId}`, timeout: 120_000 })
    .toBe(200);
}

async function restoreCreators(api: APIRequestContext, authorization: string, stored: string) {
  const headers = { authorization };
  const read = await api.get('api/v1/server-settings', { headers });
  expect(read.status(), await read.text()).toBe(200);
  const settings = (await read.json()) as Record<string, unknown>;
  delete settings.updatedAt;
  const put = await api.put('api/v1/server-settings', { headers, data: { ...settings, liveTvCreators: stored } });
  expect(put.status(), await put.text()).toBe(200);
}

async function removeLeftovers(state: Run) {
  const api = state.page.request;
  const headers = { authorization: state.authorization };
  const channels = (await (await api.get('api/v1/channels', { headers })).json()) as { id: string; name: string }[];
  for (const channel of channels.filter((c) => c.id === state.channelId || c.name === state.channelName || c.name === state.viewerChannelName)) {
    await api.delete(`api/v1/channels/${channel.id}`, { headers });
  }
  const presets = (await (await api.get('api/v1/filler-presets', { headers })).json()) as { id: string; name: string }[];
  for (const preset of presets.filter((p) => p.name === state.presetName)) {
    await api.delete(`api/v1/filler-presets/${preset.id}`, { headers });
  }
}

test.beforeAll(async ({ browser }, testInfo) => {
  // At run time, not at file level: the setup project generates the media after the files were collected.
  test.skip(!livetvMediaReady(), 'no test media (ffmpeg missing, e2e/make-media.sh)');
  const { libraryId } = readLivetvSetup(testInfo);
  run = await signedInRun(browser, testInfo.project.name, libraryId);
});

test.afterAll(async () => {
  if (run === null) return;
  const state = run;
  run = null;
  try {
    if (state.storedCreators !== null) await restoreCreators(state.page.request, state.authorization, state.storedCreators);
    if (state.viewer !== null) await deleteLivetvViewer(state.page.request, state.authorization, state.viewer.id);
    await removeLeftovers(state);
  } finally {
    await state.context.close();
  }
});

test('server settings: who may create channels is saved', async () => {
  const state = current();
  const { page } = state;
  await page.goto('');
  await openAdmin(page, 'Server settings');
  const creators = page.getByLabel('Who may create channels');
  const save = page.getByRole('button', { name: 'Save', exact: true });
  const stored = await creators.inputValue();
  state.storedCreators = stored;
  if (stored === 'adminsAndAllowed') {
    await creators.selectOption('admins');
    await saved(page, () => save.click());
  }
  await creators.selectOption({ label: 'Admins and allowed users' });
  await saved(page, () => save.click());
  await page.reload();
  await expect(page.getByLabel('Who may create channels')).toHaveValue('adminsAndAllowed');
});

test('new channel: the form creates it and opens the schedule editor', async () => {
  const state = current();
  const { page } = state;
  await openManagement(page);
  await page.getByRole('link', { name: 'New channel', exact: true }).click();
  const view = await createThroughForm(page, state.channelName, state.number, 'private');
  state.channelId = view.id;
  expect({ number: Number(view.number), visibility: view.visibility, playback: view.playback }).toEqual({
    number: state.number,
    visibility: 'private',
    playback: 'clientStitching',
  });
});

test('schedule: a block for every day with one movie chosen through the search', async () => {
  const state = current();
  const { page } = state;
  const movie = state.movies.at(0);
  if (movie === undefined) throw new Error('no movie in the setup library');
  await saveMovieBlock(page, movie.title);

  const schedule = await page.request.get(`api/v1/channels/${state.channelId ?? ''}/schedule`, { headers: { authorization: state.authorization } });
  expect(schedule.status(), await schedule.text()).toBe(200);
  const body = (await schedule.json()) as { blocks: { days: string[]; startLocal: string; entries: { sourceKind: string; sourceItemId: string | null }[] }[] };
  expect(body.blocks.map((b) => ({ days: [...b.days].sort(), startLocal: b.startLocal.slice(0, 5), kinds: b.entries.map((e) => e.sourceKind) }))).toEqual([
    { days: ['friday', 'monday', 'saturday', 'sunday', 'thursday', 'tuesday', 'wednesday'], startLocal: '00:00', kinds: ['movie'] },
  ]);
  const chosen = body.blocks[0]?.entries[0]?.sourceItemId;
  expect(state.movies.filter((m) => m.title === movie.title).map((m) => m.id)).toContain(chosen);
});

test('filler presets: a post-roll preset with a tag, assigned to the whole channel', async () => {
  const state = current();
  const { page } = state;
  await openManagement(page);
  await page.getByRole('link', { name: 'Filler presets', exact: true }).click();
  await expect(page.locator('[data-page="livetv-fillers"]')).toBeVisible();
  await page.getByRole('button', { name: 'New preset', exact: true }).click();
  const editor = page.locator('.livetv-preset-editor');
  await editor.getByLabel('Name', { exact: true }).fill(state.presetName);
  await editor.getByLabel('Role', { exact: true }).selectOption({ label: 'After' });
  await editor.getByLabel('Clip tag', { exact: true }).fill('bumper');
  await saved(page, () => editor.getByRole('button', { name: 'Create preset', exact: true }).click());
  await expect(editor.getByText('Preset created.')).toBeVisible();
  await expect(page.getByRole('button', { name: `Edit ${state.presetName}`, exact: true })).toBeVisible();

  await openManagement(page);
  await page.getByRole('link', { name: `${state.channelName} schedule`, exact: true }).click();
  await expect(page.getByRole('group', { name: /^Block 1/ })).toBeVisible();
  const channelFillers = page.getByRole('group', { name: 'Filler for the whole channel', exact: true });
  await channelFillers.getByLabel('After', { exact: true }).selectOption({ label: state.presetName });
  await saved(page, () => page.getByRole('button', { name: 'Save schedule', exact: true }).click());
  await expect(page.getByText(/^The schedule is saved\./)).toBeVisible();

  const headers = { authorization: state.authorization };
  const presets = (await (await page.request.get('api/v1/filler-presets', { headers })).json()) as { id: string; name: string; role: string; clipTag: string | null }[];
  const preset = presets.find((p) => p.name === state.presetName);
  expect(preset === undefined ? null : { role: preset.role, clipTag: preset.clipTag }).toEqual({ role: 'postRoll', clipTag: 'bumper' });
  const schedule = (await (await page.request.get(`api/v1/channels/${state.channelId ?? ''}/schedule`, { headers })).json()) as {
    fillers: { role: string; fillerPresetId: string }[];
  };
  expect(schedule.fillers).toEqual([{ role: 'postRoll', fillerPresetId: preset?.id }]);
});

test('guide: the channel shows programs and its cell opens the player', async () => {
  // The job materializes the programs after the save; the guide follows through the `channel` events.
  test.setTimeout(150_000);
  const state = current();
  const { page } = state;
  await openGuide(page);
  const watch = page.getByRole('link', { name: `Watch ${state.channelName}`, exact: true });
  const row = page.locator('.livetv-guide-row').filter({ has: watch });
  await expect.poll(async () => row.locator('.livetv-program').count(), { message: `programs of ${state.channelName}`, timeout: 120_000 }).toBeGreaterThan(0);
  await watch.click();
  await expect(page).toHaveURL(new RegExp(`/livetv/${state.channelId ?? ''}$`));
  await expect(page.locator('.livetv-player')).toBeVisible();
});

test('channel list: reached from the guide by "Channel list", it lists the channel', async () => {
  const state = current();
  await openLiveTv(state.page);
  await expect(state.page.getByRole('link', { name: `Watch ${state.channelName}`, exact: true })).toBeVisible();
});

test('audio tracks: the admin pins the second track of Two Audio Probe and sees it after a reload', async () => {
  const state = current();
  const { page } = state;
  const probe = state.movies.find((m) => m.title === 'Two Audio Probe');
  test.skip(probe === undefined, 'no Two Audio Probe in the setup library (make-media.sh without libx264)');
  if (probe === undefined) return;
  const headers = { authorization: state.authorization };
  const tracksResponse = await page.request.get(`api/v1/channels/${state.channelId ?? ''}/audio-pins/${probe.id}`, { headers });
  expect(tracksResponse.status(), await tracksResponse.text()).toBe(200);
  const second = ((await tracksResponse.json()) as { tracks: { index: number | string; language: string | null }[] }).tracks.at(1);
  // Track and pin languages are ISO 639-2/B as stored; only decide answers in BCP 47.
  expect(second?.language).toBe('ger');

  await openManagement(page);
  await page.getByRole('link', { name: `${state.channelName} schedule`, exact: true }).click();
  const section = page.getByRole('region', { name: 'Audio tracks', exact: true });
  await expect(section.getByText('No title has its own audio track on this channel yet.')).toBeVisible();
  await section.getByRole('button', { name: 'Set an audio track', exact: true }).click();
  await section.getByRole('searchbox', { name: 'Search for a movie, episode or clip' }).fill(probe.title);
  await section.getByRole('button', { name: `Choose ${probe.title}`, exact: true }).first().click();
  const tracks = section.getByRole('group', { name: 'Audio track', exact: true });
  await expect(tracks.getByRole('radio')).toHaveCount(3);
  await tracks.getByRole('radio', { name: /^German/ }).check();
  await saved(page, () => section.getByRole('button', { name: 'Save audio track', exact: true }).click());
  await expect(section.getByText('The audio track is saved.')).toBeVisible();

  const pins = await page.request.get(`api/v1/channels/${state.channelId ?? ''}/audio-pins`, { headers });
  expect(pins.status(), await pins.text()).toBe(200);
  const items = ((await pins.json()) as { items: { itemId: string; streamIndex: number | string; language: string | null }[] }).items;
  expect(items.map((p) => ({ itemId: p.itemId, streamIndex: Number(p.streamIndex), language: p.language }))).toEqual([
    { itemId: probe.id, streamIndex: Number(second?.index), language: 'ger' },
  ]);

  await page.reload();
  const row = page.getByRole('region', { name: 'Audio tracks', exact: true }).getByRole('listitem').filter({ hasText: probe.title });
  await expect(row).toHaveCount(1);
  await expect(row).toContainText('German');
  await expect(row.getByRole('button', { name: `Remove audio track of ${probe.title}`, exact: true })).toBeVisible();
});

test('audio tracks: a viewer of a public channel sees no "Audio track" button in the programs list', async ({ browser }, testInfo) => {
  test.setTimeout(300_000);
  const state = current();
  const { page } = state;
  const movie = state.movies.at(0);
  if (movie === undefined) throw new Error('no movie in the setup library');
  await openManagement(page);
  await page.getByRole('link', { name: 'New channel', exact: true }).click();
  const view = await createThroughForm(page, state.viewerChannelName, state.viewerNumber, 'allUsers');
  expect(view.visibility).toBe('allUsers');
  await saveMovieBlock(page, movie.title);
  await waitForPrograms(page.request, state.authorization, view.id);

  // The owner (an admin) gets the button: the check below is not vacuous.
  await page.goto(`livetv/${view.id}`);
  const ownerCard = page.getByRole('complementary', { name: 'List: Programs', exact: true });
  await expect(ownerCard.getByRole('button', { name: `Audio track for ${movie.title}`, exact: true }).first()).toBeVisible({ timeout: 30_000 });

  state.viewer = await createLivetvViewer(page.request, state.authorization, testInfo.project.name, [state.libraryId]);
  const context = await browser.newContext();
  try {
    const viewerPage = await context.newPage();
    const viewerAuth = await signInForToken(viewerPage, state.viewer.name, state.viewer.password);
    // The channel shows to others once its age rating is checked.
    await expect
      .poll(async () => (await viewerPage.request.get(`api/v1/channels/${view.id}`, { headers: { authorization: viewerAuth } })).status(), {
        message: `${state.viewerChannelName} visible to ${state.viewer.name}`,
        timeout: 120_000,
      })
      .toBe(200);
    await viewerPage.goto(`livetv/${view.id}`);
    const card = viewerPage.getByRole('complementary', { name: 'List: Programs', exact: true });
    await expect(card.locator('.player-queue-entry').filter({ hasText: movie.title }).first()).toBeVisible({ timeout: 30_000 });
    await expect(viewerPage.getByRole('button', { name: /^Audio track/ })).toHaveCount(0);
  } finally {
    await context.close();
  }
});

test('channel settings: deleting the channel removes it from the management list', async () => {
  const state = current();
  const { page } = state;
  await openManagement(page);
  await page.getByRole('link', { name: `Edit ${state.channelName}`, exact: true }).click();
  await expect(page.locator('[data-page="livetv-channel"]')).toBeVisible();
  await page.getByRole('button', { name: 'Delete channel', exact: true }).click();
  await saved(page, () => page.getByRole('button', { name: 'Yes, delete', exact: true }).click());
  await expect(page).toHaveURL(/\/livetv\/channels$/);
  const manage = page.locator('[data-page="livetv-manage"]');
  await expect(manage.getByRole('list', { name: 'Your channels' }).or(manage.getByText('You have no channel to manage yet.'))).toBeVisible();
  await expect(page.getByRole('link', { name: `Edit ${state.channelName}`, exact: true })).toHaveCount(0);
  const gone = await page.request.get(`api/v1/channels/${state.channelId ?? ''}`, { headers: { authorization: state.authorization } });
  expect(gone.status()).toBe(404);
  state.channelId = null;
});
