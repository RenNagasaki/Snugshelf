import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../../i18n';
import { iconPaths } from '../../ui/icons';
import type { ChannelAudioPinView, ChannelAudioTracks } from '../model';
import { iconShape, json, problem, renderLiveTv, route, type Call, type Handler } from '../testHarness';
import { AudioPins } from './AudioPins';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

const pinsPath = '/api/v1/channels/c1/audio-pins';

const pin = (over: Partial<ChannelAudioPinView> = {}): ChannelAudioPinView => ({
  itemId: 'm1',
  title: 'Two Audio Probe',
  hidden: false,
  streamIndex: 2,
  language: 'de',
  trackTitle: 'Comedy dub',
  channels: 2,
  matched: true,
  ...over,
});

const tracksOf = (itemId: string, title: string): ChannelAudioTracks => ({
  itemId,
  title,
  mediaVersionId: `${itemId}-v`,
  versions: [{ id: `${itemId}-v`, isDefault: true, width: null, height: null, runtimeTicks: null }],
  tracks: [
    { index: 1, language: 'en', title: null, channels: 2, codec: 'aac', isDefault: true },
    { index: 2, language: 'de', title: null, channels: 2, codec: 'aac', isDefault: false },
  ],
  pinnedIndex: null,
  ruleIndex: 1,
});

const card = (id: string, kind: string, title: string, showTitle: string | null = null) => ({
  id,
  libraryId: 'lib',
  kind,
  title,
  year: null,
  indexNumber: null,
  parentIndexNumber: null,
  showId: null,
  showTitle,
  poster: null,
  userState: { watched: false, inWatchlist: false, favorite: false, positionSeconds: 0 },
});

const clip = (id: string, title: string) => ({
  id,
  libraryId: 'clips',
  title,
  runtimeMs: 5000,
  contentRating: null,
  ageRating: null,
  effectiveAgeRating: null,
  tags: [],
  addedAt: '2026-01-01T00:00:00Z',
});

function renderPins(pins: () => readonly ChannelAudioPinView[], extra: Handler = () => undefined) {
  const handler: Handler = async (call) => {
    const answer = await extra(call);
    if (answer !== undefined) return answer;
    if (route(call, 'GET', pinsPath)) return json({ items: pins() });
    if (route(call, 'GET', '/api/v1/search')) {
      return json({ items: [card('m1', 'movie', 'Two Audio Probe'), card('s1', 'show', 'Two Show')], episodes: [card('ep1', 'episode', 'Pilot', 'Two Show')], people: [] });
    }
    if (route(call, 'GET', '/api/v1/clips')) return json({ items: [clip('cl1', 'Two Bumper')], nextCursor: null });
    for (const [id, title] of [['m1', 'Two Audio Probe'], ['ep1', 'Two Show: Pilot'], ['cl1', 'Two Bumper']] as const) {
      if (route(call, 'GET', `${pinsPath}/${id}`)) return json(tracksOf(id, title));
      if (route(call, 'PUT', `${pinsPath}/${id}`)) return json({ ...tracksOf(id, title), pinnedIndex: 2 });
    }
    return problem('request.not_implemented', 501);
  };
  return renderLiveTv(<AudioPins channelId="c1" />, { handler });
}

const rows = () =>
  [...document.querySelectorAll('.livetv-audio-row')].map((row) => ({
    title: row.querySelector('.livetv-source-title')?.textContent,
    track: row.querySelector('.livetv-audio-row-main > span:nth-of-type(2)')?.textContent,
    warning: row.querySelector('.livetv-warning')?.textContent ?? null,
    button: row.querySelector('button')?.getAttribute('aria-label'),
  }));

const writes = (calls: readonly Call[]) => calls.filter((c) => c.method !== 'GET').map((c) => ({ method: c.method, path: c.path, body: c.body }));

async function addThrough(search: string, choice: string) {
  fireEvent.click(await screen.findByRole('button', { name: 'Set an audio track' }));
  fireEvent.change(screen.getByRole('searchbox', { name: 'Search for a movie, episode or clip' }), { target: { value: search } });
  fireEvent.click(await screen.findByRole('button', { name: `Choose ${choice}` }));
  fireEvent.click(await screen.findByRole('radio', { name: /^German/ }));
  fireEvent.click(screen.getByRole('button', { name: 'Save audio track' }));
  expect(await screen.findByText('The audio track is saved.')).toBeTruthy();
}

describe('Schedule editor section "Audio tracks"', () => {
  it('lists the pins: title and track, a warning when unmatched, a hidden item without title', async () => {
    renderPins(() => [
      pin(),
      pin({ itemId: 'm2', title: 'Old Movie', streamIndex: 1, language: 'en', trackTitle: null, matched: false }),
      pin({ itemId: 'm3', title: null, hidden: true, language: null, trackTitle: null, matched: null }),
    ]);
    expect(await screen.findByRole('heading', { name: 'Audio tracks', level: 2 })).toBeTruthy();
    await screen.findByRole('list', { name: 'Audio tracks' });
    expect(rows()).toEqual([
      { title: 'Two Audio Probe', track: 'German · Comedy dub', warning: null, button: 'Remove audio track of Two Audio Probe' },
      {
        title: 'Old Movie',
        track: 'English',
        warning: 'This audio track no longer fits every version of the title. There the channel rule chooses.',
        button: 'Remove audio track of Old Movie',
      },
      { title: 'Hidden title', track: 'Unknown language', warning: null, button: 'Remove audio track of Hidden title' },
    ]);
    expect(iconShape(screen.getByRole('button', { name: 'Remove audio track of Old Movie' }))).toEqual({ text: '', d: iconPaths.cross });
  });

  it('says so when no title has a pin', async () => {
    renderPins(() => []);
    expect(await screen.findByText('No title has its own audio track on this channel yet.')).toBeTruthy();
  });

  it('removes a pin, also of a hidden item, with DELETE and reloads the list', async () => {
    let pins = [pin({ itemId: 'm3', title: null, hidden: true, matched: null })];
    const { calls } = renderPins(
      () => pins,
      (call) => {
        if (!route(call, 'DELETE', `${pinsPath}/m3`)) return undefined;
        pins = [];
        return new Response(null, { status: 204 });
      },
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Remove audio track of Hidden title' }));
    expect(await screen.findByText('No title has its own audio track on this channel yet.')).toBeTruthy();
    expect(writes(calls)).toEqual([{ method: 'DELETE', path: `${pinsPath}/m3`, body: undefined }]);
  });

  it('shows the error text of a refused removal', async () => {
    renderPins(
      () => [pin()],
      (call) => (route(call, 'DELETE', `${pinsPath}/m1`) ? problem('channel.edit_forbidden', 403) : undefined),
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Remove audio track of Two Audio Probe' }));
    expect((await screen.findByRole('alert')).textContent).toBe('Only the owner and admins can change this channel.');
  });

  it('shows the error text when the list cannot be read', async () => {
    renderPins(
      () => [],
      (call) => (route(call, 'GET', pinsPath) ? problem('channel.not_found', 404) : undefined),
    );
    expect((await screen.findByRole('alert')).textContent).toBe('This channel does not exist or you cannot see it.');
  });

  it('the picker offers movies, episodes and clips of the search term, and only after two characters', async () => {
    const { calls } = renderPins(() => []);
    fireEvent.click(await screen.findByRole('button', { name: 'Set an audio track' }));
    const search = screen.getByRole('searchbox', { name: 'Search for a movie, episode or clip' });
    fireEvent.change(search, { target: { value: 'T' } });
    expect(screen.getByText('Type at least 2 characters.')).toBeTruthy();
    fireEvent.change(search, { target: { value: 'Two' } });
    await screen.findByRole('button', { name: 'Choose Two Bumper' });
    await screen.findByRole('button', { name: 'Choose Two Audio Probe' });
    const results = [...document.querySelectorAll('.livetv-source-results li')].map((li) => li.textContent);
    expect(results).toEqual(['Choose Two Audio Probe Movie', 'Choose Two Show: Pilot Episode', 'Choose Two Bumper Clip']);
    expect(calls.filter((c) => route(c, 'GET', '/api/v1/clips')).map((c) => c.query.get('q'))).toEqual(['Two']);
    expect(calls.filter((c) => route(c, 'GET', '/api/v1/search')).map((c) => c.query.get('q'))).toEqual(['Two']);
  });

  it('adds a pin for a movie, an episode and a clip with the PUT of the chosen track', async () => {
    let pins: ChannelAudioPinView[] = [];
    const { calls } = renderPins(
      () => pins,
      (call) => {
        if (call.method === 'PUT') pins = [...pins, pin({ itemId: call.path.split('/').at(-1) ?? '', title: 'Added' })];
        return undefined;
      },
    );
    await addThrough('Two', 'Two Audio Probe');
    await waitFor(() => {
      expect(rows().map((r) => r.title)).toEqual(['Added']);
    });
    fireEvent.click(screen.getByRole('button', { name: 'Other title' }));
    fireEvent.change(screen.getByRole('searchbox', { name: 'Search for a movie, episode or clip' }), { target: { value: 'Two' } });
    fireEvent.click(await screen.findByRole('button', { name: 'Choose Two Show: Pilot' }));
    fireEvent.click(await screen.findByRole('radio', { name: /^German/ }));
    fireEvent.click(screen.getByRole('button', { name: 'Save audio track' }));
    await waitFor(() => {
      expect(rows()).toHaveLength(2);
    });
    expect(iconShape(screen.getByRole('button', { name: 'Close' }))).toEqual({ text: '', d: iconPaths.cross });
    fireEvent.click(screen.getByRole('button', { name: 'Close' }));
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Set an audio track' }));
    await addThrough('Two', 'Two Bumper');
    expect(writes(calls)).toEqual([
      { method: 'PUT', path: `${pinsPath}/m1`, body: { streamIndex: 2, mediaVersionId: 'm1-v' } },
      { method: 'PUT', path: `${pinsPath}/ep1`, body: { streamIndex: 2, mediaVersionId: 'ep1-v' } },
      { method: 'PUT', path: `${pinsPath}/cl1`, body: { streamIndex: 2, mediaVersionId: 'cl1-v' } },
    ]);
  });

  it('an item without audio offers no save', async () => {
    const { calls } = renderPins(
      () => [],
      (call) => (route(call, 'GET', `${pinsPath}/cl1`) ? json({ ...tracksOf('cl1', 'Two Bumper'), tracks: [], ruleIndex: null }) : undefined),
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Set an audio track' }));
    fireEvent.change(screen.getByRole('searchbox', { name: 'Search for a movie, episode or clip' }), { target: { value: 'Two' } });
    fireEvent.click(await screen.findByRole('button', { name: 'Choose Two Bumper' }));
    const section = screen.getByRole('region', { name: 'Audio tracks' });
    expect(await within(section).findByText('This title has no audio track.')).toBeTruthy();
    expect(within(section).queryByRole('button', { name: 'Save audio track' })).toBeNull();
    expect(writes(calls)).toEqual([]);
  });
});
