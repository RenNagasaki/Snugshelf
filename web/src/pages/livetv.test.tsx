import { act, cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { initI18n } from '../i18n';
import type { ChannelSummary, FillerPresetView, LiveTvOptionsView, ProgramView } from '../livetv/model';
import { json, renderLiveTv, route, type Call } from '../livetv/testHarness';
import { formatTime } from '../livetv/time';
import { LiveTvPage } from './livetv';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
});

const program = (id: number, title: string, startsAt: string, endsAt: string, over: Partial<ProgramView> = {}): ProgramView => ({
  id,
  itemId: `item-${String(id)}`,
  title,
  role: 'content',
  startsAt,
  endsAt,
  inPointMs: 0,
  outPointMs: 0,
  ...over,
});

const channel = (over: Partial<ChannelSummary> & Pick<ChannelSummary, 'id' | 'number' | 'name'>): ChannelSummary => ({
  logoUrl: null,
  ageRating: null,
  now: null,
  next: null,
  canEdit: false,
  ...over,
});

const options = (canCreateChannels: boolean): LiveTvOptionsView => ({ profiles: [], defaultTimeZone: 'Europe/Berlin', canCreateChannels });

const preset = (canEdit: boolean): FillerPresetView => ({
  id: 'p1',
  ownerUserId: 'u1',
  name: 'Bumpers',
  role: 'postRoll',
  condition: 'always',
  midRollMode: null,
  intervalMinutes: null,
  minSpacingMinutes: 8,
  clipCount: 1,
  order: 'shuffle',
  clipLibraryId: null,
  clipTag: 'bumper',
  createdAt: '2026-12-01T10:00:00Z',
  updatedAt: '2026-12-01T10:00:00Z',
  version: 1,
  canEdit,
});

function api(answers: { channels: () => ChannelSummary[]; canCreate?: boolean; presets?: FillerPresetView[] }) {
  return (call: Call) => {
    if (route(call, 'GET', '/api/v1/channels')) return json(answers.channels());
    if (route(call, 'GET', '/api/v1/livetv/options')) return json(options(answers.canCreate ?? false));
    if (route(call, 'GET', '/api/v1/filler-presets')) return json(answers.presets ?? []);
    return undefined;
  };
}

const listCalls = (calls: readonly Call[]) => calls.filter((c) => route(c, 'GET', '/api/v1/channels')).length;
const rowNames = () => within(screen.getByRole('list', { name: 'Channels' })).getAllByRole('link').map((a) => a.textContent);
const times = (start: string, end: string) => `${formatTime(start, 'en')} to ${formatTime(end, 'en')}`;

describe('Channel list /livetv', () => {
  it('renders a pre-filled raw GET /channels body from the cache without a request', async () => {
    const raw: ChannelSummary[] = [channel({ id: 'c1', number: '4', name: 'Cached One', canEdit: true })];
    const { calls } = renderLiveTv(<LiveTvPage />, {
      handler: api({ channels: () => [] }),
      prefill: (client) => {
        client.setQueryData(['livetv', 'channels'], raw);
      },
    });

    expect((await screen.findByRole('link', { name: 'Watch Cached One' })).getAttribute('href')).toBe('/livetv/c1');
    expect(screen.getByRole('link', { name: 'Manage channels' }).getAttribute('href')).toBe('/livetv/channels');
    expect(listCalls(calls)).toBe(0);
  });

  it('sorts by number, shows now and next with local times, the age rating and filler for an item-less fallback', async () => {
    const news = program(1, 'Evening News', '2026-12-02T18:00:00Z', '2026-12-02T18:30:00Z');
    const film = program(2, 'Big Buck Bunny', '2026-12-02T18:30:00Z', '2026-12-02T20:00:00Z');
    const padding = program(3, '', '2026-12-02T18:10:00Z', '2026-12-02T18:20:00Z', { itemId: null, role: 'fallback' });
    renderLiveTv(<LiveTvPage />, {
      handler: api({
        channels: () => [
          channel({ id: 'c12', number: 12, name: 'Twelve', now: padding }),
          channel({ id: 'c3', number: '3', name: 'Three', ageRating: '12', now: news, next: film }),
          channel({ id: 'c7', number: 7, name: 'Seven' }),
        ],
      }),
    });

    await screen.findByRole('link', { name: 'Watch Three' });
    expect(rowNames()).toEqual(['Watch Three', 'Watch Seven', 'Watch Twelve']);
    const rows = within(screen.getByRole('list', { name: 'Channels' })).getAllByRole('listitem');
    expect(rows[0]?.textContent).toBe(
      `3Watch Three12+NowEvening News, ${times(news.startsAt, news.endsAt)}NextBig Buck Bunny, ${times(film.startsAt, film.endsAt)}`,
    );
    expect(rows[1]?.textContent).toBe('7Watch SevenNowNothing on air right now.');
    expect(rows[2]?.textContent).toBe(`12Watch TwelveNowFiller, ${times(padding.startsAt, padding.endsAt)}`);
    expect(screen.getByRole('link', { name: 'Watch Seven' }).getAttribute('href')).toBe('/livetv/c7');
  });

  it('shows the empty state and no management link without any right', async () => {
    const { calls } = renderLiveTv(<LiveTvPage />, { handler: api({ channels: () => [], presets: [preset(false)] }) });

    expect(await screen.findByText('No channel is on air here yet.')).toBeDefined();
    await waitFor(() => {
      expect(calls.filter((c) => c.path === '/api/v1/filler-presets' || c.path === '/api/v1/livetv/options')).toHaveLength(2);
    });
    expect(screen.queryByRole('link', { name: 'Manage channels' })).toBeNull();
  });

  it('offers "Manage channels" to an owner of presets without channels and without the create right', async () => {
    renderLiveTv(<LiveTvPage />, { handler: api({ channels: () => [channel({ id: 'c1', number: 1, name: 'Foreign' })], presets: [preset(true)] }) });

    expect(await screen.findByRole('link', { name: 'Manage channels' })).toBeDefined();
  });

  it('offers "Manage channels" with the create right of GET /livetv/options', async () => {
    renderLiveTv(<LiveTvPage />, { handler: api({ channels: () => [], canCreate: true }) });

    expect(await screen.findByRole('link', { name: 'Manage channels' })).toBeDefined();
  });

  it('has no page link to the guide (the sidebar has it)', async () => {
    renderLiveTv(<LiveTvPage />, { handler: api({ channels: () => [channel({ id: 'c1', number: 1, name: 'One', canEdit: true })] }) });

    await screen.findByRole('link', { name: 'Manage channels' });
    expect(screen.getAllByRole('link').map((a) => a.getAttribute('aria-label') ?? a.textContent)).toEqual(['Manage channels', 'Watch One', 'Create an API key']);
  });

  it('drops a row on a removed event and refetches on updated and programs', async () => {
    let list = [channel({ id: 'c1', number: 1, name: 'One' }), channel({ id: 'c2', number: 2, name: 'Two' })];
    const { calls, send } = renderLiveTv(<LiveTvPage />, { handler: api({ channels: () => list }) });
    await screen.findByRole('link', { name: 'Watch Two' });
    expect(listCalls(calls)).toBe(1);

    list = [channel({ id: 'c1', number: 1, name: 'One' })];
    send('channel', { type: 'channel', channelId: 'c2', change: 'removed' });
    await waitFor(() => {
      expect(screen.queryByRole('link', { name: 'Watch Two' })).toBeNull();
    });
    expect(listCalls(calls)).toBe(2);

    send('channel', { type: 'channel', channelId: 'c1', change: 'updated' });
    await waitFor(() => {
      expect(listCalls(calls)).toBe(3);
    });
    send('channel', { type: 'channel', channelId: 'c1', change: 'programs' });
    await waitFor(() => {
      expect(listCalls(calls)).toBe(4);
    });
    send('item', { id: 'x' });
    send('channel', { type: 'channel', channelId: 'c1', change: 'renamed' });
    expect(listCalls(calls)).toBe(4);
  });

  it('refetches once when the earliest shown now ends', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    vi.setSystemTime(new Date('2026-12-02T18:05:00Z'));
    const early = program(1, 'Short', '2026-12-02T18:00:00Z', '2026-12-02T18:10:00Z');
    const late = program(2, 'Long', '2026-12-02T18:00:00Z', '2026-12-02T19:00:00Z');
    const following = program(3, 'After', '2026-12-02T18:10:00Z', '2026-12-02T18:40:00Z');
    let first = true;
    const { calls } = renderLiveTv(<LiveTvPage />, {
      handler: api({
        channels: () => {
          const now = first ? early : following;
          first = false;
          return [channel({ id: 'c1', number: 1, name: 'One', now }), channel({ id: 'c2', number: 2, name: 'Two', now: late })];
        },
      }),
    });
    await screen.findByText('Short');

    await act(() => vi.advanceTimersByTimeAsync(4 * 60_000));
    expect(listCalls(calls)).toBe(1);
    await act(() => vi.advanceTimersByTimeAsync(60_000 + 100));
    expect(await screen.findByText('After')).toBeDefined();
    expect(listCalls(calls)).toBe(2);
  });

  it('refetches the list once when a logo fails, then shows the row without a logo', async () => {
    let round = 0;
    const { calls } = renderLiveTv(<LiveTvPage />, {
      handler: api({
        channels: () => {
          round += 1;
          return [channel({ id: 'c1', number: 1, name: 'One', logoUrl: `api/v1/channels/c1/logo?v=h&st=${String(round)}` })];
        },
      }),
    });
    await screen.findByRole('link', { name: 'Watch One' });
    const logo = () => document.querySelector('img.livetv-logo');
    expect(logo()?.getAttribute('src')).toBe('/api/v1/channels/c1/logo?v=h&st=1');
    expect(logo()?.getAttribute('alt')).toBe('');

    fireEvent.error(logo() as Element);
    await waitFor(() => {
      expect(logo()?.getAttribute('src')).toBe('/api/v1/channels/c1/logo?v=h&st=2');
    });
    expect(listCalls(calls)).toBe(2);

    fireEvent.error(logo() as Element);
    await waitFor(() => {
      expect(logo()).toBeNull();
    });
    expect(listCalls(calls)).toBe(2);
    expect(screen.getByRole('link', { name: 'Watch One' })).toBeDefined();
  });
});
