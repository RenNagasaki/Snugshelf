import { act, cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { initI18n } from '../../i18n';
import type { GuideChannel, ProgramView } from '../model';
import { iconPaths } from '../../ui/icons';
import { iconShape, json, problem, renderLiveTv, route, type Call } from '../testHarness';
import { formatTime } from '../time';
import { GuidePage } from './GuidePage';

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
  startsAt: `2026-06-01T${startsAt}:00Z`,
  endsAt: `2026-06-01T${endsAt}:00Z`,
  inPointMs: 0,
  outPointMs: 0,
  ...over,
});

const channels: GuideChannel[] = [
  { id: 'c3', number: '3', name: 'Edges', logoUrl: null, programs: [program(31, 'Early', '09:00', '10:30'), program(32, 'Late', '15:30', '17:00')] },
  {
    id: 'c1',
    number: 1,
    name: 'Das Erste',
    logoUrl: null,
    programs: [program(11, 'Teaser', '10:00', '10:05'), program(12, 'News', '10:05', '10:30'), program(13, 'Film', '10:30', '12:00')],
  },
  { id: 'c5', number: 5, name: 'Empty', logoUrl: null, programs: [] },
  { id: 'c2', number: 2, name: 'Docs', logoUrl: null, programs: [program(21, 'Doc', '10:15', '11:45')] },
  { id: 'c4', number: 4, name: 'Pad', logoUrl: null, programs: [program(41, '', '10:30', '10:40', { itemId: null, role: 'fallback' })] },
];

const guideCalls = (calls: readonly Call[]) => calls.filter((c) => route(c, 'GET', '/api/v1/guide'));
const lastWindow = (calls: readonly Call[]) => {
  const call = guideCalls(calls).at(-1);
  return [call?.query.get('from'), call?.query.get('to')];
};
const name = (title: string, start: string, end: string) =>
  `${title}, ${formatTime(`2026-06-01T${start}:00Z`, 'en', 'UTC')} to ${formatTime(`2026-06-01T${end}:00Z`, 'en', 'UTC')}`;
const props = (element: Element | null) => {
  const box = element?.closest('.livetv-program');
  return box instanceof HTMLElement ? [box.style.getPropertyValue('--start'), box.style.getPropertyValue('--span')] : null;
};

function renderGuide(answer: (call: Call) => Response = () => json(channels), at = '2026-06-01T10:07:00Z', timeZone = 'UTC') {
  vi.useFakeTimers({ shouldAdvanceTime: true });
  vi.setSystemTime(new Date(at));
  return renderLiveTv(<GuidePage timeZone={timeZone} />, { handler: (call) => (route(call, 'GET', '/api/v1/guide') ? answer(call) : undefined) });
}

describe('Guide /livetv/guide', () => {
  it.each([
    ['a create right', { canCreateChannels: true }, [], true],
    ['an editable channel', { canCreateChannels: false }, [{ id: 'c1', name: 'One', canEdit: true }], true],
    ['neither', { canCreateChannels: false }, [{ id: 'c1', name: 'One', canEdit: false }], false],
  ])('links the channel list and, with %s, offers "Manage channels" as an icon link', async (_, options, list, manage) => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    vi.setSystemTime(new Date('2026-06-01T10:07:00Z'));
    const asked = new Set<string>();
    renderLiveTv(<GuidePage timeZone="UTC" />, {
      handler: (call) => {
        asked.add(call.path);
        if (route(call, 'GET', '/api/v1/guide')) return json(channels);
        if (route(call, 'GET', '/api/v1/livetv/options')) return json({ profiles: [], defaultTimeZone: 'UTC', ...options });
        if (route(call, 'GET', '/api/v1/channels')) return json(list);
        return route(call, 'GET', '/api/v1/filler-presets') ? json([]) : undefined;
      },
    });
    expect((await screen.findByRole('link', { name: 'Channel list' })).getAttribute('href')).toBe('/livetv');
    if (manage) {
      const link = await screen.findByRole('link', { name: 'Manage channels' });
      expect(link.getAttribute('href')).toBe('/livetv/channels');
      expect(iconShape(link)).toEqual({ text: '', d: iconPaths.sliders });
    } else {
      await waitFor(() => {
        expect(asked.size).toBe(4);
      });
      await screen.findByText('Empty');
      expect(screen.queryByRole('link', { name: 'Manage channels' })).toBeNull();
    }
  });

  it('asks for six hours from the local half hour and pages by exactly three hours', async () => {
    const { calls } = renderGuide();
    await screen.findByRole('link', { name: name('News', '10:05', '10:30') });
    expect(lastWindow(calls)).toEqual(['2026-06-01T10:00:00.000Z', '2026-06-01T16:00:00.000Z']);

    expect(iconShape(screen.getByRole('button', { name: 'Earlier' }))).toEqual({ text: '', d: iconPaths.previous });
    expect(iconShape(screen.getByRole('button', { name: 'Later' }))).toEqual({ text: '', d: iconPaths.next });
    fireEvent.click(screen.getByRole('button', { name: 'Later' }));
    await waitFor(() => {
      expect(lastWindow(calls)).toEqual(['2026-06-01T13:00:00.000Z', '2026-06-01T19:00:00.000Z']);
    });
    fireEvent.click(screen.getByRole('button', { name: 'Earlier' }));
    fireEvent.click(screen.getByRole('button', { name: 'Earlier' }));
    await waitFor(() => {
      expect(lastWindow(calls)).toEqual(['2026-06-01T07:00:00.000Z', '2026-06-01T13:00:00.000Z']);
    });
    for (const call of guideCalls(calls)) {
      expect(Date.parse(call.query.get('to') ?? '') - Date.parse(call.query.get('from') ?? '')).toBe(6 * 3_600_000);
    }

    const before = guideCalls(calls).length;
    fireEvent.click(screen.getByRole('button', { name: 'Now' }));
    await screen.findByRole('link', { name: name('News', '10:05', '10:30') });
    expect(guideCalls(calls)).toHaveLength(before);
  });

  it('places 10:15 to 11:45 at minute 15 for 90 minutes and moves the same element after paging', async () => {
    renderGuide();
    const doc = await screen.findByRole('button', { name: name('Doc', '10:15', '11:45') });
    expect(props(doc)).toEqual(['15', '90']);

    fireEvent.click(screen.getByRole('button', { name: 'Earlier' }));
    await waitFor(() => {
      expect(props(doc)).toEqual(['195', '90']);
    });
    expect(screen.getByRole('button', { name: name('Doc', '10:15', '11:45') })).toBe(doc);
  });

  it('clips programs at both window edges', async () => {
    renderGuide();
    expect(props(await screen.findByRole('link', { name: name('Early', '09:00', '10:30') }))).toEqual(['0', '30']);
    expect(props(screen.getByRole('button', { name: name('Late', '15:30', '17:00') }))).toEqual(['330', '30']);
  });

  it('links the channel and the airing program to the player, past and future programs show details', async () => {
    const { router } = renderGuide();
    const airing = await screen.findByRole('link', { name: name('News', '10:05', '10:30') });
    expect(airing.getAttribute('aria-current')).toBe('true');
    expect(airing.closest('.livetv-program')?.textContent).toContain('on now');
    expect(screen.getByRole('link', { name: 'Watch Das Erste' }).getAttribute('href')).toBe('/livetv/c1');
    expect(screen.queryByRole('link', { name: name('Teaser', '10:00', '10:05') })).toBeNull();
    expect(screen.queryByRole('link', { name: name('Film', '10:30', '12:00') })).toBeNull();

    const film = screen.getByRole('button', { name: name('Film', '10:30', '12:00') });
    expect(film.getAttribute('aria-current')).toBeNull();
    fireEvent.click(film);
    expect(film.getAttribute('aria-expanded')).toBe('true');
    const details = document.getElementById(film.getAttribute('aria-controls') ?? '');
    expect(details?.hidden).toBe(false);
    expect(details?.textContent).toContain('Film');
    fireEvent.keyDown(film, { key: 'Escape' });
    expect(details?.hidden).toBe(true);
    expect(document.activeElement).toBe(film);

    const teaser = screen.getByRole('button', { name: name('Teaser', '10:00', '10:05') });
    fireEvent.click(teaser);
    expect(teaser.getAttribute('aria-expanded')).toBe('true');

    fireEvent.click(airing);
    await waitFor(() => {
      expect(router.state.location.pathname).toBe('/livetv/c1');
    });
  });

  it('sorts rows by number, names filler and reads empty rows by window', async () => {
    const { calls } = renderGuide();
    await screen.findByRole('link', { name: 'Watch Das Erste' });
    const rows = within(screen.getByRole('list', { name: 'Channels' })).getAllByRole('listitem');
    expect(rows.map((row) => within(row).getAllByRole('link')[0]?.textContent)).toEqual([
      'Watch Das Erste', 'Watch Docs', 'Watch Edges', 'Watch Pad', 'Watch Empty',
    ]);
    expect(screen.getByRole('button', { name: name('Filler', '10:30', '10:40') })).toBeDefined();
    expect(rows[4]?.textContent).toContain('Not planned yet');

    fireEvent.click(screen.getByRole('button', { name: 'Later' }));
    await waitFor(() => {
      expect(lastWindow(calls)[0]).toBe('2026-06-01T13:00:00.000Z');
    });
    expect(within(screen.getAllByRole('listitem')[4] as HTMLElement).getByText('Not planned yet')).toBeDefined();

    fireEvent.click(screen.getByRole('button', { name: 'Earlier' }));
    fireEvent.click(screen.getByRole('button', { name: 'Earlier' }));
    fireEvent.click(screen.getByRole('button', { name: 'Earlier' }));
    await waitFor(() => {
      expect(lastWindow(calls)[0]).toBe('2026-06-01T04:00:00.000Z');
    });
    await waitFor(() => {
      expect(within(screen.getAllByRole('listitem')[4] as HTMLElement).getByText('No longer in the guide')).toBeDefined();
    });
  });

  it('shows the axis by local time and places by UTC on the Berlin daylight-saving end', async () => {
    const night: GuideChannel[] = [
      { id: 'n', number: 1, name: 'Night', logoUrl: null, programs: [program(1, 'Hour', '00:30', '01:30', { startsAt: '2026-10-25T00:30:00Z', endsAt: '2026-10-25T01:30:00Z' })] },
    ];
    const { calls } = renderGuide(() => json(night), '2026-10-24T23:40:00Z', 'Europe/Berlin');
    await screen.findByRole('link', { name: 'Watch Night' });
    expect(lastWindow(calls)).toEqual(['2026-10-24T23:30:00.000Z', '2026-10-25T05:30:00.000Z']);
    const ticks = [...document.querySelectorAll('.livetv-tick')].slice(0, 5).map((tick) => tick.textContent);
    const local = (utc: string) => formatTime(utc, 'en', 'Europe/Berlin');
    expect(ticks).toEqual([
      local('2026-10-24T23:30:00Z'), local('2026-10-25T00:00:00Z'), local('2026-10-25T00:30:00Z'), local('2026-10-25T01:00:00Z'), local('2026-10-25T01:30:00Z'),
    ]);
    expect(ticks[1]).toBe(ticks[3]);
    expect(props(document.querySelector('.livetv-program button'))).toEqual(['60', '60']);
  });

  it('shows the request.invalid text for a 400 and the empty state for no channel', async () => {
    renderGuide(() => problem('request.invalid', 400));
    expect((await screen.findByRole('alert')).textContent).toBe('The request is not valid.');
    cleanup();

    renderGuide(() => json([]));
    expect(await screen.findByText('No channel is on air here yet.')).toBeDefined();
  });

  it('refetches the window on a channel event and when the now line passes a program end', async () => {
    const { calls, send } = renderGuide();
    await screen.findByRole('link', { name: name('News', '10:05', '10:30') });
    expect(guideCalls(calls)).toHaveLength(1);

    send('channel', { type: 'channel', channelId: 'c1', change: 'programs' });
    await waitFor(() => {
      expect(guideCalls(calls)).toHaveLength(2);
    });

    await act(() => vi.advanceTimersByTimeAsync(22 * 60_000));
    expect(guideCalls(calls)).toHaveLength(2);
    await act(() => vi.advanceTimersByTimeAsync(60_000 + 100));
    await waitFor(() => {
      expect(guideCalls(calls)).toHaveLength(3);
    });
    expect((await screen.findByRole('link', { name: name('Film', '10:30', '12:00') })).getAttribute('aria-current')).toBe('true');
  });
});
