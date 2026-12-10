import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../../i18n';
import { liveTvKeys } from '../api';
import type { ChannelView, FillerPresetView, ScheduleBlockView, ScheduleEntryView, ScheduleView } from '../model';
import { iconPaths } from '../../ui/icons';
import { iconShape, admin, json, problem, renderLiveTv, route, type Call, type Handler } from '../testHarness';
import { ScheduleEditorPage } from './ScheduleEditorPage';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

const channel = (over: Partial<ChannelView> = {}): ChannelView => ({
  id: 'c1',
  number: 7,
  name: 'Movies',
  description: null,
  ownerUserId: 'u1',
  visibility: 'private',
  memberIds: [],
  playback: 'default',
  timeZone: 'Europe/Berlin',
  roundStartMinutes: null,
  profileKey: 'hd',
  lowProfileKey: null,
  audioLanguage: null,
  subtitleRule: 'off',
  subtitleLanguage: null,
  logoUrl: null,
  logoPosition: 'topLeft',
  logoMode: 'always',
  ageRating: null,
  hasUnrated: false,
  ratingStale: false,
  createdAt: '2026-01-01T00:00:00Z',
  updatedAt: '2026-01-01T00:00:00Z',
  version: 3,
  canEdit: true,
  ...over,
});

const preset = (id: string, name: string, role: FillerPresetView['role'], ownerUserId = 'u1'): FillerPresetView => ({
  id,
  ownerUserId,
  name,
  role,
  condition: 'always',
  midRollMode: null,
  intervalMinutes: null,
  minSpacingMinutes: 8,
  clipCount: 1,
  order: 'shuffle',
  clipLibraryId: null,
  clipTag: 'bumper',
  createdAt: '2026-01-01T00:00:00Z',
  updatedAt: '2026-01-01T00:00:00Z',
  version: 1,
  canEdit: ownerUserId === 'u1',
});

const presets = [preset('p-own', 'Bumpers', 'postRoll'), preset('p-tail', 'Pads', 'tail'), preset('p-ident', 'Idents', 'ident'), preset('p-other', 'Foreign bumpers', 'postRoll', 'u9')];

const entry = (over: Partial<ScheduleEntryView> = {}): ScheduleEntryView => ({
  id: 'e0',
  sourceKind: 'movie',
  sourceItemId: 'm0',
  sourcePlaylistId: null,
  order: 'chronological',
  playMode: 'one',
  count: null,
  durationMinutes: null,
  fixedStartLocal: null,
  minRepeatDistance: null,
  customTitle: null,
  keepMultiPartTogether: false,
  sourceTitle: 'Old movie',
  sourceForbidden: false,
  ...over,
});

const morning = (over: Partial<ScheduleBlockView> = {}): ScheduleBlockView => ({
  id: 'b0',
  name: 'Morning',
  days: ['monday'],
  startLocal: '06:00:00',
  entries: [entry()],
  fillers: [],
  ...over,
});

const schedule = (over: Partial<ScheduleView> = {}): ScheduleView => ({ version: '5', fillers: [], blocks: [morning()], ...over });

const card = (id: string, kind: string, title: string) => ({
  id,
  libraryId: 'lib',
  kind,
  title,
  year: null,
  indexNumber: null,
  parentIndexNumber: null,
  showId: null,
  showTitle: null,
  poster: null,
  userState: { watched: false, inWatchlist: false, favorite: false, positionSeconds: 0 },
});

let ids = 0;
/** A server answer to a PUT: the sent schedule with ids for new blocks and entries and the next version. */
function echo(body: ScheduleView): ScheduleView {
  return {
    ...body,
    version: String(Number(body.version) + 1),
    blocks: body.blocks.map((b) => ({ ...b, id: b.id ?? `b${String(++ids)}`, entries: b.entries.map((e) => ({ ...e, id: e.id ?? `e${String(++ids)}` })) })),
  };
}

interface State {
  channel: () => Response;
  schedule: () => Response;
}

function renderSchedule(state: Partial<State> & { put?: (call: Call) => Response }, extra: Handler = () => undefined, auth?: typeof admin) {
  ids = 0;
  const handler: Handler = async (call) => {
    const answer = await extra(call);
    if (answer !== undefined) return answer;
    if (route(call, 'GET', '/api/v1/channels/c1')) return (state.channel ?? (() => json(channel())))();
    if (route(call, 'GET', '/api/v1/channels/c1/schedule')) return (state.schedule ?? (() => json(schedule())))();
    if (route(call, 'PUT', '/api/v1/channels/c1/schedule')) return (state.put ?? ((c: Call) => json(echo(c.body as ScheduleView))))(call);
    if (route(call, 'GET', '/api/v1/filler-presets')) return json(presets);
    if (route(call, 'GET', '/api/v1/search')) {
      return json({ items: [card('m1', 'movie', 'Big Buck Bunny'), card('s1', 'show', 'Sintel Show')], episodes: [card('ep1', 'episode', 'Pilot')], people: [] });
    }
    if (route(call, 'GET', '/api/v1/items/s1/children')) return json([card('se1', 'season', 'Season 1')]);
    if (route(call, 'GET', '/api/v1/playlists')) return json([{ id: 'pl1', name: 'Mine', entryCount: 2, updatedAt: '2026-01-01T00:00:00Z' }]);
    if (route(call, 'GET', '/api/v1/channels/c1/audio-pins')) return json({ items: [] });
    return problem('request.not_implemented', 501);
  };
  return renderLiveTv(<ScheduleEditorPage id="c1" />, { handler, ...(auth === undefined ? {} : { auth }) });
}

const puts = (all: readonly Call[]) => all.filter((c) => route(c, 'PUT', '/api/v1/channels/c1/schedule')).map((c) => c.body as ScheduleView);
const group = (name: string, root: HTMLElement = document.body) => within(root).getByRole('group', { name });
const saveSchedule = () => {
  fireEvent.click(screen.getByRole('button', { name: 'Save schedule' }));
};
const saved = 'The schedule is saved. It is rebuilt from the end of the running program.';

async function pick(slot: HTMLElement, search: string, ...choices: string[]) {
  fireEvent.click(within(slot).getByRole('button', { name: 'Choose source' }));
  fireEvent.change(within(slot).getByRole('searchbox'), { target: { value: search } });
  for (const choice of choices) fireEvent.click(await within(slot).findByRole('button', { name: `Choose ${choice}` }));
}

async function addEntry(block: HTMLElement, n: number) {
  fireEvent.click(within(block).getByRole('button', { name: 'Add slot' }));
  return within(block).findByRole('group', { name: `Slot ${String(n)}` });
}

const newEntryView = (over: Partial<ScheduleEntryView>): ScheduleEntryView => entry({ id: null, sourceItemId: null, sourceTitle: null, ...over });

describe('Schedule editor /livetv/channels/$id/schedule', () => {
  it('shows the section "Audio tracks" below the schedule form, outside it', async () => {
    renderSchedule({});
    const form = await screen.findByRole('form', { name: 'Schedule' });
    const section = await screen.findByRole('region', { name: 'Audio tracks' });
    expect(form.contains(section)).toBe(false);
    expect(form.compareDocumentPosition(section) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(await within(section).findByText('No title has its own audio track on this channel yet.')).toBeTruthy();
  });

  it('loads blocks, entries and fillers and saves the exact body after adding a block, a movie, a season and a channel-wide preset', async () => {
    const { calls } = renderSchedule({});
    const first = await screen.findByRole('group', { name: 'Block 1' });
    expect(within(first).getByLabelText<HTMLInputElement>('Block name').value).toBe('Morning');
    expect(within(first).getByLabelText<HTMLInputElement>('Start time').value).toBe('06:00');
    expect(within(first).getAllByText('Time zone of the channel: Europe/Berlin').length).toBeGreaterThan(0);
    expect(within(group('Slot 1', first)).getByText('Old movie')).toBeTruthy();

    fireEvent.change(within(group('Filler for the whole channel')).getByLabelText('After'), { target: { value: 'p-own' } });
    fireEvent.click(screen.getByRole('button', { name: 'Add block' }));
    const second = await screen.findByRole('group', { name: 'Block 2' });
    await pick(await addEntry(second, 1), 'Big', 'Big Buck Bunny');
    const seasonSlot = await addEntry(second, 2);
    fireEvent.change(within(seasonSlot).getByLabelText('Source kind'), { target: { value: 'season' } });
    await pick(seasonSlot, 'Sin', 'Sintel Show', 'Sintel Show: Season 1');
    expect(within(seasonSlot).getByText('Sintel Show: Season 1')).toBeTruthy();
    saveSchedule();

    expect(await screen.findByText(saved)).toBeTruthy();
    expect(puts(calls)).toEqual([
      {
        version: '5',
        fillers: [{ role: 'postRoll', fillerPresetId: 'p-own' }],
        blocks: [
          morning(),
          {
            id: null,
            name: null,
            days: ['sunday', 'monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday'],
            startLocal: '00:00:00',
            entries: [
              newEntryView({ sourceItemId: 'm1', sourceTitle: 'Big Buck Bunny' }),
              newEntryView({ sourceKind: 'season', sourceItemId: 'se1', sourceTitle: 'Sintel Show: Season 1' }),
            ],
            fillers: [],
          },
        ],
      },
    ]);
  });

  it('checks client rules before the request and marks the input with the server path', async () => {
    const { calls } = renderSchedule({});
    const slot = group('Slot 1', await screen.findByRole('group', { name: 'Block 1' }));
    fireEvent.change(within(slot).getByLabelText('Plays'), { target: { value: 'count' } });
    fireEvent.change(within(slot).getByLabelText('Number of titles'), { target: { value: '101' } });
    saveSchedule();
    expect(await within(slot).findByText('Enter a number from 1 to 100.')).toBeTruthy();
    expect(within(slot).getByLabelText('Number of titles').getAttribute('aria-invalid')).toBe('true');
    expect(puts(calls)).toEqual([]);
    fireEvent.change(within(slot).getByLabelText('Number of titles'), { target: { value: '100' } });
    saveSchedule();
    await screen.findByText(saved);
    expect(puts(calls)[0]?.blocks[0]?.entries[0]).toMatchObject({ playMode: 'count', count: 100 });
  });

  it('switching play mode, order and kind clears the fields that no longer apply', async () => {
    const { calls } = renderSchedule({});
    const slot = group('Slot 1', await screen.findByRole('group', { name: 'Block 1' }));
    fireEvent.change(within(slot).getByLabelText('Plays'), { target: { value: 'count' } });
    fireEvent.change(within(slot).getByLabelText('Number of titles'), { target: { value: '4' } });
    fireEvent.change(within(slot).getByLabelText('Order'), { target: { value: 'random' } });
    fireEvent.change(within(slot).getByLabelText('Minimum repeat distance'), { target: { value: '3' } });
    fireEvent.change(within(slot).getByLabelText('Plays'), { target: { value: 'flood' } });
    fireEvent.change(within(slot).getByLabelText('Order'), { target: { value: 'shuffle' } });
    expect(within(slot).queryByLabelText('Number of titles')).toBeNull();
    expect(within(slot).queryByLabelText('Minimum repeat distance')).toBeNull();
    fireEvent.change(within(slot).getByLabelText('Source kind'), { target: { value: 'show' } });
    expect(within(slot).getByText('No source chosen')).toBeTruthy();
    await pick(slot, 'Sin', 'Sintel Show');
    saveSchedule();
    await screen.findByText(saved);
    expect(puts(calls)[0]?.blocks[0]?.entries[0]).toEqual(
      entry({ sourceKind: 'show', sourceItemId: 's1', sourceTitle: 'Sintel Show', order: 'shuffle', playMode: 'flood', count: null, minRepeatDistance: null }),
    );
  });

  it.each([
    ['schedule.invalid', 400, 'blocks[0].name', 'Block name'],
    ['channel.source_forbidden', 403, 'blocks[0].entries[0].sourceItemId', null],
  ])('maps the field of a server %s to its input', async (code, status, field, label) => {
    renderSchedule({ put: () => problem(code, status, { field }) });
    const block = await screen.findByRole('group', { name: 'Block 1' });
    saveSchedule();
    if (label !== null) {
      await waitFor(() => {
        expect(within(block).getByLabelText(label).getAttribute('aria-invalid')).toBe('true');
      });
      expect(within(block).getByText('The schedule is not valid. Check the marked fields.')).toBeTruthy();
    } else {
      expect(await within(group('Slot 1', block)).findByText('The schedule uses a title from a shelf the owner cannot see.')).toBeTruthy();
    }
  });

  it('keeps forbidden entries read-only with their id, movable and deletable', async () => {
    const forbidden = entry({ id: 'e1', sourceItemId: 'hidden', sourceTitle: null, sourceForbidden: true });
    const { calls } = renderSchedule({ schedule: () => json(schedule({ blocks: [morning({ entries: [entry(), forbidden] })] })) });
    const block = await screen.findByRole('group', { name: 'Block 1' });
    const slot = group('Slot 2', block);
    expect(within(slot).getByText('The owner can no longer see this title. The slot stays as it is; you can move or remove it.')).toBeTruthy();
    expect(within(slot).getByLabelText('Source kind').hasAttribute('disabled')).toBe(true);
    expect(within(slot).getByLabelText('Order').hasAttribute('disabled')).toBe(true);
    expect(within(slot).queryByRole('button', { name: 'Choose source' })).toBeNull();
    expect(iconShape(within(slot).getByRole('button', { name: 'Move slot up' }))).toEqual({ text: '', d: iconPaths.up });
    expect(iconShape(within(slot).getByRole('button', { name: 'Move slot down' }))).toEqual({ text: '', d: iconPaths.down });
    expect(iconShape(within(slot).getByRole('button', { name: 'Remove slot' }))).toEqual({ text: '', d: iconPaths.cross });
    fireEvent.click(within(slot).getByRole('button', { name: 'Move slot up' }));
    saveSchedule();
    await screen.findByText(saved);
    expect(puts(calls)[0]?.blocks[0]?.entries.map((e) => e.id)).toEqual(['e1', 'e0']);
    expect(puts(calls)[0]?.blocks[0]?.entries[0]).toEqual(forbidden);

    fireEvent.click(within(group('Slot 1', group('Block 1'))).getByRole('button', { name: 'Remove slot' }));
    saveSchedule();
    await waitFor(() => {
      expect(puts(calls)[1]?.blocks[0]?.entries.map((e) => e.id)).toEqual(['e0']);
    });
  });

  it('as admin on another user\'s channel offers only that owner\'s presets and no playlists', async () => {
    renderSchedule({}, () => undefined, admin);
    const block = await screen.findByRole('group', { name: 'Block 1' });
    const after = within(group('Filler for the whole channel')).getByLabelText('After');
    expect(within(after).getAllByRole('option').map((o) => o.textContent)).toEqual(['None', 'Bumpers']);
    const slot = group('Slot 1', block);
    const playlist = within(within(slot).getByLabelText('Source kind')).getByRole<HTMLOptionElement>('option', { name: 'Playlist' });
    expect(playlist.disabled).toBe(true);
    expect(within(slot).getByText('Only the owner can add playlists.')).toBeTruthy();
  });

  it('offers the playlists of the owner', async () => {
    const { calls } = renderSchedule({});
    const slot = group('Slot 1', await screen.findByRole('group', { name: 'Block 1' }));
    expect(within(within(slot).getByLabelText('Source kind')).getByRole<HTMLOptionElement>('option', { name: 'Playlist' }).disabled).toBe(false);
    fireEvent.change(within(slot).getByLabelText('Source kind'), { target: { value: 'playlist' } });
    fireEvent.click(within(slot).getByRole('button', { name: 'Choose source' }));
    fireEvent.click(await within(slot).findByRole('button', { name: 'Choose Mine' }));
    saveSchedule();
    await screen.findByText(saved);
    expect(puts(calls)[0]?.blocks[0]?.entries[0]).toMatchObject({ id: 'e0', sourceKind: 'playlist', sourceItemId: null, sourcePlaylistId: 'pl1' });
  });

  it('keeps a previous owner\'s preset unchanged and labelled', async () => {
    const stored = schedule({ fillers: [{ role: 'postRoll', fillerPresetId: 'p-other' }] });
    const { calls } = renderSchedule({ schedule: () => json(stored) });
    const fillers = group('Filler for the whole channel', await screen.findByRole('form', { name: 'Schedule' }));
    expect(within(fillers).getByText('Foreign bumpers (preset of another user)')).toBeTruthy();
    expect(within(fillers).queryByLabelText('After')).toBeNull();
    saveSchedule();
    await screen.findByText(saved);
    expect(puts(calls)[0]?.fillers).toEqual([{ role: 'postRoll', fillerPresetId: 'p-other' }]);

    fireEvent.click(within(fillers).getByRole('button', { name: 'Remove After preset' }));
    expect(within(fillers).getByLabelText('After')).toBeTruthy();
    saveSchedule();
    await waitFor(() => {
      expect(puts(calls)[1]?.fillers).toEqual([]);
    });
  });

  it.each([
    ['Padding', 'p-tail', 'Padding plays only at round start times; this channel has none.'],
    ['Channel ident', 'p-ident', 'Channel idents play only at round start times; this channel has none.'],
  ])('hints that %s needs round start times', async (label, presetId, text) => {
    renderSchedule({});
    const fillers = group('Filler for the whole channel', await screen.findByRole('form', { name: 'Schedule' }));
    expect(within(fillers).queryByText(text)).toBeNull();
    fireEvent.change(within(fillers).getByLabelText(label), { target: { value: presetId } });
    expect(within(fillers).getByText(text)).toBeTruthy();
  });

  it('keeps the baseline version after a refetch and shows the change', async () => {
    const state = { current: schedule() };
    const { calls, client } = renderSchedule({ schedule: () => json(state.current) });
    const block = await screen.findByRole('group', { name: 'Block 1' });
    state.current = schedule({ version: '6', blocks: [morning({ name: 'Elsewhere' })] });
    await client.invalidateQueries({ queryKey: liveTvKeys.schedule('c1') });
    expect(await screen.findByText('This channel changed in the meantime.')).toBeTruthy();
    expect(within(block).getByLabelText<HTMLInputElement>('Block name').value).toBe('Morning');
    saveSchedule();
    await waitFor(() => {
      expect(puts(calls).map((b) => b.version)).toEqual(['5']);
    });
  });

  it('saves twice with the server ids and version of the first response and no change notice', async () => {
    const { calls, client } = renderSchedule({});
    await screen.findByRole('group', { name: 'Block 1' });
    fireEvent.click(screen.getByRole('button', { name: 'Add block' }));
    await screen.findByRole('group', { name: 'Block 2' });
    saveSchedule();
    await screen.findByText(saved);
    expect(puts(calls)[0]?.blocks[1]?.id).toBeNull();

    await client.invalidateQueries({ queryKey: liveTvKeys.schedule('c1') });
    const second = group('Block 2');
    await pick(await addEntry(second, 1), 'Big', 'Big Buck Bunny');
    saveSchedule();
    await waitFor(() => {
      expect(puts(calls)).toHaveLength(2);
    });
    expect(puts(calls)[1]).toMatchObject({ version: '6', blocks: [{ id: 'b0' }, { id: 'b1', entries: [{ id: null, sourceItemId: 'm1' }] }] });
    await screen.findByText(saved);
    expect(screen.queryByText('This channel changed in the meantime.')).toBeNull();
  });

  it('offers a reload after a 409 and edits the reloaded schedule', async () => {
    const state = { current: schedule() };
    const { calls } = renderSchedule({ schedule: () => json(state.current), put: () => problem('channel.version_conflict', 409) });
    await screen.findByRole('group', { name: 'Block 1' });
    saveSchedule();
    expect(await screen.findByText('The channel changed in the meantime. Reload it and try again.')).toBeTruthy();
    state.current = schedule({ version: '7', blocks: [morning({ name: 'Evening' })] });
    fireEvent.click(screen.getByRole('button', { name: 'Reload' }));
    expect(await screen.findByDisplayValue('Evening')).toBeTruthy();
    saveSchedule();
    await waitFor(() => {
      expect(puts(calls).map((b) => b.version)).toEqual(['5', '7']);
    });
  });

  it.each([
    ['canEdit false', { channel: () => json(channel({ canEdit: false })) }, 'Only the owner and admins can change this channel.'],
    ['a 403 of the schedule', { schedule: () => problem('channel.edit_forbidden', 403) }, 'Only the owner and admins can change this channel.'],
    ['a 404', { channel: () => problem('channel.not_found', 404), schedule: () => problem('channel.not_found', 404) }, 'This channel does not exist or you cannot see it.'],
  ])('shows the screen for %s without a form', async (_, state, text) => {
    renderSchedule(state);
    expect(await screen.findByText(text)).toBeTruthy();
    expect(screen.queryByRole('form')).toBeNull();
  });

  it('shows not_found after a removed event', async () => {
    const state = { gone: false };
    const gone = () => problem('channel.not_found', 404);
    const { send } = renderSchedule({ channel: () => (state.gone ? gone() : json(channel())), schedule: () => (state.gone ? gone() : json(schedule())) });
    await screen.findByRole('form', { name: 'Schedule' });
    state.gone = true;
    send('channel', { channelId: 'c1', change: 'removed' });
    expect(await screen.findByText('This channel does not exist or you cannot see it.')).toBeTruthy();
    expect(screen.queryByRole('form')).toBeNull();
  });
});
