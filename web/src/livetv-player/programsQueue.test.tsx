import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render, renderHook, screen, waitFor, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { iconShape } from '../livetv/testHarness';
import { formatTime } from '../livetv/time';
import { QueuePanel, type QueueSource } from '../player/queue';
import { iconPaths } from '../ui/icons';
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

describe('useProgramsQueue: "Audio track" for editors', () => {
  const tracksPath = '/api/v1/channels/c1/audio-pins/i2';
  const tracks = {
    itemId: 'i2',
    title: 'Movie',
    mediaVersionId: 'v1',
    versions: [{ id: 'v1', isDefault: true, width: null, height: null, runtimeTicks: null }],
    tracks: [
      { index: 1, language: 'en', title: null, channels: 2, codec: 'aac', isDefault: true },
      { index: 2, language: 'de', title: 'Comedy dub', channels: 2, codec: 'aac', isDefault: false },
    ],
    pinnedIndex: 2,
    ruleIndex: 1,
  };

  function audioApi() {
    const writes: { method: string; path: string; body: unknown }[] = [];
    const fetch = async (request: Request) => {
      const url = new URL(request.url);
      if (url.pathname === '/api/v1/guide') return guideOf([movie, padding])();
      const reply = (body: unknown, status = 200) => new Response(body === null ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
      if (url.pathname !== tracksPath) return reply({ status: 501, code: 'request.not_implemented', title: 'x' }, 501);
      if (request.method === 'GET') return reply(tracks);
      const text = await request.text();
      writes.push({ method: request.method, path: url.pathname, body: text === '' ? undefined : (JSON.parse(text) as unknown) });
      return request.method === 'DELETE' ? reply(null, 204) : reply(tracks);
    };
    return { writes, fetch };
  }

  function Stage({ canEdit, onStageKey }: { readonly canEdit: boolean; readonly onStageKey: (key: string) => void }) {
    const source = useProgramsQueue('c1', null, () => serverTime, canEdit);
    return (
      <div
        className="player-stage"
        data-testid="stage"
        onKeyDown={(e) => {
          onStageKey(e.key);
        }}
      >
        <QueuePanel source={source} variant="overlay" id="q" />
      </div>
    );
  }

  function renderStage(fetch: (request: Request) => Promise<Response>, canEdit: boolean) {
    const keys: string[] = [];
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <ServicesProvider services={services(fetch)}>
        <QueryClientProvider client={client}>
          <Stage
            canEdit={canEdit}
            onStageKey={(key) => {
              keys.push(key);
            }}
          />
        </QueryClientProvider>
      </ServicesProvider>,
    );
    return keys;
  }

  it('adds the action only with canEdit and only to programs with an item, outside the entry', async () => {
    const plain = renderQueue(guideApi(guideOf([movie, padding])).fetch, null, () => serverTime);
    await loaded(plain.result);
    expect(plain.result.current.entries.map((e) => e.action)).toEqual([undefined, undefined]);
    plain.unmount();

    renderStage(audioApi().fetch, true);
    const region = await screen.findByRole('region', { name: 'List: Programs' });
    const button = await screen.findByRole('button', { name: 'Audio track for Movie' });
    expect(within(region).getAllByRole('button', { name: /^Audio track/ }).map((b) => b.textContent)).toEqual(['Audio track']);
    expect(button.closest('.player-queue-item')).toBeNull();
    expect(button.closest('li')?.querySelector('.player-queue-title')?.textContent).toContain('Movie');
    cleanup();

    renderStage(audioApi().fetch, false);
    await screen.findByText('Movie');
    expect(screen.queryAllByRole('button', { name: /^Audio track/ })).toEqual([]);
  });

  it('opens the dialog inside the stage overlay, keeps keys from the stage, saves with PUT and returns the focus', async () => {
    const api = audioApi();
    const keys = renderStage(api.fetch, true);
    fireEvent.click(await screen.findByRole('button', { name: 'Audio track for Movie' }));
    const dialog = await screen.findByRole('dialog', { name: 'Audio track: Movie' });
    expect(screen.getByTestId('stage').contains(dialog)).toBe(true);
    const german = await within(dialog).findByRole<HTMLInputElement>('radio', { name: /^German/ });
    expect(german.checked).toBe(true);
    fireEvent.keyDown(german, { key: 'Escape' });
    expect(keys).toEqual([]);
    fireEvent.click(within(dialog).getByRole('radio', { name: /^English/ }));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save audio track' }));
    await waitFor(() => {
      expect(screen.queryByRole('dialog')).toBeNull();
    });
    expect(api.writes).toEqual([{ method: 'PUT', path: tracksPath, body: { streamIndex: 1, mediaVersionId: 'v1' } }]);
    // useFocusReturn focuses in a passive effect, which can run after the dialog is already gone.
    await waitFor(() => {
      expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Audio track for Movie' }));
    });
  });

  it('"Channel rule" removes the pin with DELETE; Close leaves without a write', async () => {
    const api = audioApi();
    renderStage(api.fetch, true);
    fireEvent.click(await screen.findByRole('button', { name: 'Audio track for Movie' }));
    let dialog = await screen.findByRole('dialog', { name: 'Audio track: Movie' });
    expect(iconShape(within(dialog).getByRole('button', { name: 'Close' }))).toEqual({ text: '', d: iconPaths.cross });
    expect(within(dialog).getByRole('button', { name: 'Close' }).dataset).toMatchObject({ tip: 'Close', tipPos: 'below', tipAlign: 'end' });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Close' }));
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Audio track for Movie' }));

    fireEvent.click(screen.getByRole('button', { name: 'Audio track for Movie' }));
    dialog = await screen.findByRole('dialog', { name: 'Audio track: Movie' });
    fireEvent.click(await within(dialog).findByRole('radio', { name: /^Channel rule/ }));
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save audio track' }));
    await waitFor(() => {
      expect(screen.queryByRole('dialog')).toBeNull();
    });
    expect(api.writes).toEqual([{ method: 'DELETE', path: tracksPath, body: undefined }]);
  });
});
