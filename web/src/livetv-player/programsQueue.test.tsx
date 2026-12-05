import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render, renderHook, screen, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { formatTime } from '../livetv/time';
import { QueuePanel, type QueueSource } from '../player/queue';
import type { LiveEngine, ProgramView } from './engine';
import { programsTickMs, programsWindow, useProgramsQueue } from './programsQueue';

const program = (id: number, title: string, startsAt: string, endsAt: string, role: ProgramView['role'] = 'content', itemId: string | null = `i${String(id)}`): ProgramView => ({
  id,
  itemId,
  title,
  role,
  startsAt,
  endsAt,
  inPointMs: 0,
  outPointMs: Date.parse(endsAt) - Date.parse(startsAt),
});

const early = program(1, 'Early Show', '2026-12-02T19:00:00Z', '2026-12-02T20:00:00Z');
const movie = program(2, 'Movie', '2026-12-02T20:00:00Z', '2026-12-02T21:00:00Z');
const padding = program(3, '', '2026-12-02T21:00:00Z', '2026-12-02T21:30:00Z', 'fallback', null);
const late = program(4, 'Late Show', '2026-12-02T21:30:00Z', '2026-12-02T23:00:00Z');

const serverTime = Date.parse('2026-12-02T20:41:10.000Z');

function guideApi(answer: () => Response) {
  const requests: { from: string | null; to: string | null; channelIds: string[] }[] = [];
  const fetch = (request: Request) => {
    const url = new URL(request.url);
    requests.push({ from: url.searchParams.get('from'), to: url.searchParams.get('to'), channelIds: url.searchParams.getAll('channelIds') });
    return Promise.resolve(answer());
  };
  return { requests, fetch };
}

const guideOf = (programs: readonly ProgramView[]) => () =>
  new Response(JSON.stringify([{ id: 'c1', number: 5, name: 'Channel 5', logoUrl: null, programs: [...programs].reverse() }]), {
    status: 200,
    headers: { 'Content-Type': 'application/json' },
  });

function services(fetch: (request: Request) => Promise<Response>): AppServices {
  const session = { subscribe: () => () => undefined, getState: () => ({ status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd1' }) } as unknown as AuthSession;
  return { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events: { subscribe: () => () => undefined } as unknown as EventHub };
}

function fakeEngine(canSeek: boolean, shownAt: () => number) {
  const calls: string[] = [];
  const engine: LiveEngine = {
    canGoLive: true,
    start: () => Promise.resolve(),
    stop: () => Promise.resolve(),
    pause: () => undefined,
    resume: () => Promise.resolve(),
    goLive: () => Promise.resolve(),
    setMuted: () => undefined,
    setVolume: () => undefined,
    canSeek,
    seekRange: () => (canSeek ? { start: new Date(movie.startsAt), end: new Date(serverTime) } : null),
    seekTo: (at) => {
      calls.push(at.toISOString());
      return Promise.resolve();
    },
    pictureInPictureElement: () => null,
    shownAt: () => new Date(shownAt()),
  };
  return { engine, calls };
}

function renderQueue(fetch: (request: Request) => Promise<Response>, engine: LiveEngine | null, serverNow: () => number) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const wrapper = ({ children }: { readonly children: ReactNode }) => (
    <ServicesProvider services={services(fetch)}>
      <QueryClientProvider client={client}>{children}</QueryClientProvider>
    </ServicesProvider>
  );
  return renderHook(() => useProgramsQueue('c1', engine, serverNow), { wrapper });
}

const loaded = async (result: { readonly current: QueueSource }) => {
  await waitFor(() => {
    expect(result.current.entries.length + (result.current.error === undefined ? 0 : 1)).toBeGreaterThan(0);
  });
};

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
});

describe('programsWindow', () => {
  it('runs from the full hour 2 h before to the full hour 6 h or more after the server time', () => {
    expect(programsWindow(serverTime)).toEqual({ from: '2026-12-02T18:00:00.000Z', to: '2026-12-03T03:00:00.000Z' });
  });

  it('keeps one window for the whole hour', () => {
    expect(programsWindow(Date.parse('2026-12-02T20:00:00.000Z'))).toEqual(programsWindow(Date.parse('2026-12-02T20:59:59.999Z')));
    expect(programsWindow(Date.parse('2026-12-02T21:00:00.000Z')).from).toBe('2026-12-02T19:00:00.000Z');
  });
});

describe('useProgramsQueue', () => {
  it('lists the guide groups of the channel by start time with past, current and upcoming by the shown time', async () => {
    const api = guideApi(guideOf([early, movie, padding, late]));
    const fake = fakeEngine(false, () => Date.parse('2026-12-02T20:30:00.000Z'));
    const { result } = renderQueue(api.fetch, fake.engine, () => serverTime);
    await loaded(result);
    expect(api.requests).toEqual([{ from: '2026-12-02T18:00:00.000Z', to: '2026-12-03T03:00:00.000Z', channelIds: ['c1'] }]);
    const source = result.current;
    expect({ kind: source.kind, button: source.buttonLabel, name: source.name, sub: source.sub }).toEqual({ kind: 'programs', button: 'Programs', name: 'Channel 5', sub: '4 programs' });
    expect(source.entries.map((e) => ({ key: e.key, number: e.number, title: e.title, meta: e.meta, state: e.state, target: e.target }))).toEqual([
      { key: '1', number: formatTime(early.startsAt, 'en'), title: 'Early Show', meta: 'Over', state: 'past', target: null },
      { key: '2', number: formatTime(movie.startsAt, 'en'), title: 'Movie', meta: `Running until ${formatTime(movie.endsAt, 'en')}`, state: 'current', target: null },
      { key: '3', number: formatTime(padding.startsAt, 'en'), title: 'Filler', meta: `Until ${formatTime(padding.endsAt, 'en')}`, state: 'upcoming', target: null },
      { key: '4', number: formatTime(late.startsAt, 'en'), title: 'Late Show', meta: `Until ${formatTime(late.endsAt, 'en')}`, state: 'upcoming', target: null },
    ]);
    expect(source.actions).toEqual([]);
    expect(source.error).toBeUndefined();
  });

  it('follows the shown time, keeps the entries while nothing changes, and asks once per hour', async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
    const api = guideApi(guideOf([early, movie, padding, late]));
    // waitFor polls with setInterval, which is faked here; yield macrotasks until the condition holds instead.
    const settle = async (done: () => boolean) => {
      for (let i = 0; i < 500 && !done(); i++) {
        await act(async () => {
          await new Promise((resolve) => setTimeout(resolve, 0));
        });
      }
    };
    let shown = Date.parse('2026-12-02T20:59:58.000Z');
    let now = serverTime;
    const fake = fakeEngine(false, () => shown);
    const { result } = renderQueue(api.fetch, fake.engine, () => now);
    await settle(() => result.current.entries.length === 4);
    expect(result.current.entries).toHaveLength(4);
    const before = result.current.entries;
    shown += 1000;
    act(() => {
      vi.advanceTimersByTime(programsTickMs);
    });
    expect(result.current.entries).toBe(before);
    shown += 1000;
    now = Date.parse('2026-12-02T21:00:05.000Z');
    act(() => {
      vi.advanceTimersByTime(programsTickMs);
    });
    expect(result.current.entries.map((e) => e.state)).toEqual(['past', 'past', 'current', 'upcoming']);
    await settle(() => api.requests.length >= 2);
    expect(api.requests.map((r) => r.from)).toEqual(['2026-12-02T18:00:00.000Z', '2026-12-02T19:00:00.000Z']);
  });

  it('shows the error text when the guide refuses, and no entries', async () => {
    const api = guideApi(() => new Response(JSON.stringify({ status: 404, code: 'channel.not_found', title: 'x' }), { status: 404, headers: { 'Content-Type': 'application/problem+json' } }));
    const { result } = renderQueue(api.fetch, null, () => serverTime);
    await loaded(result);
    expect(result.current.error).toBe('The programs cannot be loaded right now. The channel keeps playing.');
    expect(result.current.entries).toEqual([]);
  });

  it('offers "From the start" only where the engine can seek, seeking to the start of the seek range', async () => {
    const stitching = fakeEngine(false, () => serverTime);
    const first = renderQueue(guideApi(guideOf([movie])).fetch, stitching.engine, () => serverTime);
    await loaded(first.result);
    expect(first.result.current.actions).toEqual([]);
    first.unmount();

    const live = fakeEngine(true, () => serverTime);
    const { result } = renderQueue(guideApi(guideOf([movie])).fetch, live.engine, () => serverTime);
    await loaded(result);
    render(<QueuePanel source={result.current} variant="card" />);
    fireEvent.click(screen.getByRole('button', { name: 'From the start' }));
    expect(live.calls).toEqual([movie.startsAt.replace('Z', '.000Z')]);
    expect(document.querySelectorAll('.player-queue-card a')).toHaveLength(0);
    expect(document.querySelector('[aria-current="true"]')?.textContent).toContain('Movie');
  });
});
