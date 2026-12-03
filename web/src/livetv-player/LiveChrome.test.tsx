import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider, useParams } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import { useSyncExternalStore } from 'react';
import { afterAll, afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import type { DecideResponse } from '../player/playbackMachine';
import type { LiveEngine, LiveEngineState, LiveProgramState, ProgramView } from './engine';
import {
  LiveChrome,
  logoTickMs,
  logoVisible,
  neighbourChannel,
  nowNextShowMs,
  type ChannelSummary,
  type ChannelView,
  type LiveChromeProps,
} from './LiveChrome';
import { registerStitchEngine, stitchMutedEvent, type StitchView } from './stitch';

const program = (
  id: number,
  title: string,
  startsAt: string,
  endsAt: string,
  role: ProgramView['role'] = 'content',
  itemId: string | null = `i${String(id)}`,
): ProgramView => ({
  id,
  itemId,
  title,
  role,
  startsAt,
  endsAt,
  inPointMs: 0,
  outPointMs: Date.parse(endsAt) - Date.parse(startsAt),
});

const movieA = program(7, 'Movie A', '2026-12-02T20:05:00Z', '2026-12-02T21:30:00Z');
const bumper = program(8, 'Bumper', '2026-12-02T21:30:00Z', '2026-12-02T21:30:03Z', 'postRoll');
const movieB = program(9, 'Movie B', '2026-12-02T21:30:03Z', '2026-12-02T23:00:00Z');
const liveShow = program(12, 'Live Show', '2026-12-02T23:00:00Z', '2026-12-03T00:00:00Z');

const summary = (id: string, number: number, now: ProgramView | null = null, next: ProgramView | null = null): ChannelSummary => ({
  id,
  number,
  name: `Channel ${String(number)}`,
  logoUrl: null,
  ageRating: null,
  now,
  next,
  canEdit: false,
});

const channelView = (overrides: Partial<ChannelView> = {}): ChannelView => ({
  id: 'c1',
  number: 5,
  name: 'Channel 5',
  description: null,
  ownerUserId: 'u1',
  visibility: 'allUsers',
  memberIds: [],
  playback: 'clientStitching',
  timeZone: 'UTC',
  roundStartMinutes: null,
  profileKey: '1080p',
  lowProfileKey: null,
  audioLanguage: null,
  subtitleRule: 'off',
  subtitleLanguage: null,
  logoUrl: null,
  logoPosition: 'topRight',
  logoMode: 'always',
  ageRating: null,
  hasUnrated: false,
  ratingStale: false,
  createdAt: '2026-12-01T00:00:00Z',
  updatedAt: '2026-12-01T00:00:00Z',
  version: 1,
  canEdit: false,
  ...overrides,
});

/** Times as the chrome shows them: local `HH:mm`, computed independently of `Intl`. */
const hhmm = (iso: string) => {
  const date = new Date(iso);
  return `${String(date.getHours()).padStart(2, '0')}:${String(date.getMinutes()).padStart(2, '0')}`;
};

type ChromeState = Omit<LiveChromeProps, 'channelId'>;

function store(initial: ChromeState) {
  let value = initial;
  const listeners = new Set<() => void>();
  return {
    get: () => value,
    subscribe: (listener: () => void) => {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },
    set: (next: Partial<ChromeState>) => {
      value = { ...value, ...next };
      for (const listener of listeners) listener();
    },
  };
}

function fakeEngine() {
  const muted: boolean[] = [];
  let shown: Date | null = null;
  const engine: LiveEngine = {
    canGoLive: true,
    start: () => Promise.resolve(),
    stop: () => Promise.resolve(),
    pause: () => undefined,
    resume: () => Promise.resolve(),
    goLive: () => Promise.resolve(),
    setMuted: (value) => {
      muted.push(value);
    },
    shownAt: () => shown,
  };
  return {
    engine,
    muted,
    setShown: (at: string | null) => {
      shown = at === null ? null : new Date(at);
    },
  };
}

function viewSource(initial: StitchView | null) {
  let current = initial;
  const listeners = new Set<() => void>();
  return {
    source: {
      current: () => current,
      subscribe: (listener: () => void) => {
        listeners.add(listener);
        return () => {
          listeners.delete(listener);
        };
      },
    },
    swap: (next: StitchView | null) => {
      current = next;
      for (const listener of listeners) listener();
    },
  };
}

/** A stitch engine with its overlay element in the document, as the real engine registers it. */
function stitchEngine(view: StitchView | null = null) {
  const fake = fakeEngine();
  const overlay = document.createElement('div');
  overlay.className = 'stitch-overlay';
  document.body.append(overlay);
  const views = viewSource(view);
  registerStitchEngine(fake.engine, overlay, views.source);
  return { ...fake, overlay, views };
}

const json = (body: unknown) =>
  Promise.resolve(new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } }));

function channelApi(channels: ChannelSummary[], channel: ChannelView = channelView()) {
  const data = { channels, channel };
  const calls: string[] = [];
  const fetch = (request: Request) => {
    const path = new URL(request.url).pathname;
    calls.push(path);
    if (path === '/api/v1/channels') return json(data.channels);
    const match = /^\/api\/v1\/channels\/([^/]+)$/.exec(path);
    if (match !== null) return json({ ...data.channel, id: match[1] });
    return Promise.resolve(new Response(null, { status: 404 }));
  };
  return { data, calls, fetch };
}

function services(fetch: (request: Request) => Promise<Response>): AppServices {
  const session = {
    subscribe: () => () => undefined,
    getState: () => ({ status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd1' }),
  } as unknown as AuthSession;
  return {
    baseUrl: '/base',
    session,
    api: createApiClient({ baseUrl: 'http://test', fetch }),
    events: { subscribe: () => () => undefined } as unknown as EventHub,
  };
}

const settle = async () => {
  await act(async () => {
    for (let i = 0; i < 5; i++) await vi.advanceTimersByTimeAsync(0);
  });
};

const advance = async (ms: number) => {
  await act(async () => {
    await vi.advanceTimersByTimeAsync(ms);
  });
  await settle();
};

async function renderChrome(options: { channels: ChannelSummary[]; channel?: ChannelView; initial: ChromeState; at?: string }) {
  const api = channelApi(options.channels, options.channel);
  const props = store(options.initial);
  const root = createRootRoute({ component: () => <Outlet /> });
  const page = createRoute({
    getParentRoute: () => root,
    path: '/livetv/$id',
    component: function Page() {
      const { id = '' } = useParams({ strict: false });
      const current = useSyncExternalStore(props.subscribe, props.get);
      return <LiveChrome key={id} channelId={id} {...current} />;
    },
  });
  const router = createRouter({
    routeTree: root.addChildren([page]),
    history: createMemoryHistory({ initialEntries: [`/livetv/${options.at ?? 'c1'}`] }),
  });
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <ServicesProvider services={services(api.fetch)}>
      <QueryClientProvider client={queryClient}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  await act(async () => {
    await router.load();
  });
  await settle();
  const update = async (next: Partial<ChromeState>) => {
    act(() => {
      props.set(next);
    });
    await settle();
  };
  return { api, router, queryClient, update };
}

const chrome = () => document.querySelector<HTMLElement>('.livetv-chrome');
const text = (selector: string, scope: ParentNode = document) => scope.querySelector(selector)?.textContent ?? null;
const live = (programState: ProgramView, next: ProgramView | null = null): LiveProgramState => ({ program: programState, next });
const isOpen = (scope: ParentNode) => scope.querySelector('.livetv-nownext-overlay')?.classList.contains('is-open') ?? null;

beforeAll(async () => {
  await initI18n(['en']);
});

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval'] });
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  document.body.replaceChildren();
});

describe('neighbourChannel', () => {
  const channels = [summary('c5', 5), summary('c2', 2), summary('c9', 9)];

  it('goes to the next higher number and wraps to the lowest', () => {
    expect(neighbourChannel(channels, 'c2', 'up')?.id).toBe('c5');
    expect(neighbourChannel(channels, 'c5', 'up')?.id).toBe('c9');
    expect(neighbourChannel(channels, 'c9', 'up')?.id).toBe('c2');
  });

  it('goes to the next lower number and wraps to the highest', () => {
    expect(neighbourChannel(channels, 'c9', 'down')?.id).toBe('c5');
    expect(neighbourChannel(channels, 'c5', 'down')?.id).toBe('c2');
    expect(neighbourChannel(channels, 'c2', 'down')?.id).toBe('c9');
  });

  it('has no neighbour with a single channel or an unknown id', () => {
    expect(neighbourChannel([summary('c5', 5)], 'c5', 'up')).toBeNull();
    expect(neighbourChannel([summary('c5', 5)], 'c5', 'down')).toBeNull();
    expect(neighbourChannel(channels, 'c7', 'up')).toBeNull();
  });

  it('compares numbers that the API sends as strings numerically', () => {
    expect(neighbourChannel([summary('c10', 10), { ...summary('c9', 9), number: '9' }], 'c9', 'up')?.id).toBe('c10');
  });
});

describe('logoVisible', () => {
  const start = Date.parse(movieA.startsAt);

  it.each([
    { elapsedMs: 0, visible: true },
    { elapsedMs: 14_999, visible: true },
    { elapsedMs: 15_000, visible: false },
    { elapsedMs: 600_000, visible: true },
    { elapsedMs: 614_999, visible: true },
    { elapsedMs: 615_000, visible: false },
    { elapsedMs: -1, visible: false },
  ])('intermittent at elapsed $elapsedMs ms on a content program: $visible', ({ elapsedMs, visible }) => {
    expect(logoVisible('intermittent', movieA, start + elapsedMs)).toBe(visible);
  });

  it('intermittent is hidden on a filler program and without a frame', () => {
    expect(logoVisible('intermittent', bumper, Date.parse(bumper.startsAt))).toBe(false);
    expect(logoVisible('intermittent', movieA, null)).toBe(false);
  });

  it('always is visible on a filler program too', () => {
    expect(logoVisible('always', bumper, Date.parse(bumper.startsAt) + 1000)).toBe(true);
    expect(logoVisible('always', null, null)).toBe(true);
  });
});

describe('LiveChrome', () => {
  it.each<{ state: LiveEngineState; badge: boolean }>([
    { state: 'starting', badge: false },
    { state: 'playing', badge: true },
    { state: 'buffering', badge: true },
    { state: 'paused', badge: false },
    { state: 'timeshift', badge: false },
    { state: 'ended', badge: false },
  ])('live badge in state $state: $badge', async ({ state, badge }) => {
    await renderChrome({ channels: [summary('c1', 5, movieA)], initial: { state: live(movieA), engine: null, engineState: state } });
    expect(text('.livetv-badge')).toBe(badge ? 'Live' : null);
  });

  it('shows now from the engine and next from the summary with local times, and the raw program id', async () => {
    await renderChrome({
      channels: [summary('c1', 5, movieA, movieB)],
      initial: { state: live(movieA, bumper), engine: null, engineState: 'playing' },
    });
    expect(chrome()?.dataset.programId).toBe('7');
    expect(text('.livetv-nownext-now .livetv-nownext-label')).toBe('Now');
    expect(text('.livetv-nownext-now .livetv-nownext-title')).toBe('Movie A');
    expect(text('.livetv-nownext-now .livetv-nownext-time')).toBe(`${hhmm(movieA.startsAt)} - ${hhmm(movieA.endsAt)}`);
    expect(text('.livetv-nownext-next .livetv-nownext-title')).toBe('Movie B');
    expect(text('.livetv-nownext-next .livetv-nownext-time')).toBe(`${hhmm(movieB.startsAt)} - ${hhmm(movieB.endsAt)}`);
  });

  it('shows the no-program text for an empty title, a missing next and a non-content summary next', async () => {
    const untitled = { ...movieA, title: '' };
    const fallback = program(20, 'Off air', movieA.endsAt, '2026-12-02T22:00:00Z', 'fallback', null);
    await renderChrome({
      channels: [summary('c1', 5, untitled, fallback)],
      initial: { state: live(untitled), engine: null, engineState: 'playing' },
    });
    expect(text('.livetv-nownext-now .livetv-nownext-title')).toBe('No program');
    expect(text('.livetv-nownext-now .livetv-nownext-time')).toBeNull();
    expect(text('.livetv-nownext-next .livetv-nownext-title')).toBe('No program');
  });

  it('during a post-roll shows the folded content title, refetches the channels and does not re-open the overlay', async () => {
    const stitch = stitchEngine();
    const { api, update } = await renderChrome({
      channels: [summary('c1', 5, movieA, movieB)],
      initial: { state: live(movieA, bumper), engine: stitch.engine, engineState: 'playing' },
    });
    expect(isOpen(stitch.overlay)).toBe(true);
    await advance(nowNextShowMs - 1);
    expect(isOpen(stitch.overlay)).toBe(true);
    await advance(1);
    expect(isOpen(stitch.overlay)).toBe(false);
    const listCalls = api.calls.filter((path) => path === '/api/v1/channels').length;

    await update({ state: live(bumper, movieB) });
    expect(chrome()?.dataset.programId).toBe('8');
    expect(text('.livetv-nownext-now .livetv-nownext-title', stitch.overlay)).toBe('Movie A');
    expect(isOpen(stitch.overlay)).toBe(false);
    expect(api.calls.filter((path) => path === '/api/v1/channels')).toHaveLength(listCalls + 1);

    api.data.channels = [summary('c1', 5, movieB, liveShow)];
    await update({ state: live(movieB, liveShow) });
    expect(text('.livetv-nownext-now .livetv-nownext-title', stitch.overlay)).toBe('Movie B');
    expect(isOpen(stitch.overlay)).toBe(true);
    expect(api.calls.filter((path) => path === '/api/v1/channels')).toHaveLength(listCalls + 2);
  });

  it("in timeshift with a post-roll shows the engine's preceding content program, not the live summary", async () => {
    const { update } = await renderChrome({
      channels: [summary('c1', 5, liveShow, null)],
      initial: { state: live(movieA, bumper), engine: null, engineState: 'timeshift' },
    });
    expect(text('.livetv-nownext-now .livetv-nownext-title')).toBe('Movie A');
    expect(text('.livetv-nownext-next .livetv-nownext-title')).toBe('No program');

    await update({ state: live(bumper, movieB) });
    expect(text('.livetv-nownext-now .livetv-nownext-title')).toBe('Movie A');
    expect(text('.livetv-nownext-next .livetv-nownext-title')).toBe('Movie B');
  });

  it('in timeshift with a filler and no content program seen shows the no-program text', async () => {
    await renderChrome({
      channels: [summary('c1', 5, liveShow, null)],
      initial: { state: live(bumper, movieB), engine: null, engineState: 'timeshift' },
    });
    expect(text('.livetv-nownext-now .livetv-nownext-title')).toBe('No program');
  });

  it('re-opens the overlay with the info button and the i key', async () => {
    const stitch = stitchEngine();
    await renderChrome({
      channels: [summary('c1', 5, movieA)],
      initial: { state: live(movieA), engine: stitch.engine, engineState: 'playing' },
    });
    await advance(nowNextShowMs);
    expect(isOpen(stitch.overlay)).toBe(false);
    fireEvent.click(screen.getByRole('button', { name: 'Show now and next' }));
    await settle();
    expect(isOpen(stitch.overlay)).toBe(true);
    await advance(nowNextShowMs);
    expect(isOpen(stitch.overlay)).toBe(false);
    fireEvent.keyDown(chrome() as HTMLElement, { key: 'i' });
    await settle();
    expect(isOpen(stitch.overlay)).toBe(true);
  });

  it('keeps the overlay open while the chrome has hover', async () => {
    const stitch = stitchEngine();
    await renderChrome({
      channels: [summary('c1', 5, movieA)],
      initial: { state: live(movieA), engine: stitch.engine, engineState: 'playing' },
    });
    fireEvent.mouseEnter(chrome() as HTMLElement);
    await advance(nowNextShowMs * 2);
    expect(isOpen(stitch.overlay)).toBe(true);
    fireEvent.mouseLeave(chrome() as HTMLElement);
    await settle();
    expect(isOpen(stitch.overlay)).toBe(false);
  });

  it('renders now/next, logo and subtitles into the stitch overlay', async () => {
    const stitch = stitchEngine();
    await renderChrome({
      channels: [summary('c1', 5, movieA)],
      channel: channelView({ logoUrl: 'api/v1/channels/c1/logo?v=1', logoMode: 'always', logoPosition: 'bottomLeft' }),
      initial: { state: live(movieA), engine: stitch.engine, engineState: 'playing' },
    });
    const root = chrome() as HTMLElement;
    expect(root.querySelector('.livetv-nownext')).toBeNull();
    expect(stitch.overlay.querySelector('.livetv-nownext-overlay')).not.toBeNull();
    const loader = stitch.overlay.querySelector('img.livetv-logo-loader');
    expect(loader?.getAttribute('src')).toBe('/base/api/v1/channels/c1/logo?v=1');
    fireEvent.load(loader as Element);
    await settle();
    const logo = stitch.overlay.querySelector<HTMLImageElement>('img.livetv-logo');
    expect(logo?.className).toBe('livetv-logo livetv-logo-bottomLeft');
    expect(logo?.getAttribute('alt')).toBe('');
    expect(logo?.hidden).toBe(false);
    expect(root.querySelector('img')).toBeNull();
  });

  it('renders now/next inline and neither logo nor subtitles for another engine', async () => {
    const other = fakeEngine();
    await renderChrome({
      channels: [summary('c1', 5, movieA)],
      channel: channelView({ logoUrl: 'api/v1/channels/c1/logo?v=1', logoMode: 'always' }),
      initial: { state: live(movieA), engine: other.engine, engineState: 'playing' },
    });
    const root = chrome() as HTMLElement;
    expect(text('.livetv-nownext-now .livetv-nownext-title', root)).toBe('Movie A');
    expect(document.querySelector('img')).toBeNull();
    expect(document.querySelector('.player-subtitles')).toBeNull();
  });

  it('shows an intermittent logo only in its windows, judged by shownAt once per second', async () => {
    const stitch = stitchEngine();
    const start = Date.parse(movieA.startsAt);
    stitch.setShown(new Date(start + 10_000).toISOString());
    const { update } = await renderChrome({
      channels: [summary('c1', 5, movieA)],
      channel: channelView({ logoUrl: 'api/v1/channels/c1/logo?v=1', logoMode: 'intermittent' }),
      initial: { state: live(movieA), engine: stitch.engine, engineState: 'playing' },
    });
    fireEvent.load(stitch.overlay.querySelector('img.livetv-logo-loader') as Element);
    await advance(logoTickMs);
    const logo = () => stitch.overlay.querySelector<HTMLImageElement>('img.livetv-logo');
    expect(logo()?.hidden).toBe(false);

    stitch.setShown(new Date(start + 15_000).toISOString());
    await advance(logoTickMs - 1);
    expect(logo()?.hidden).toBe(false);
    await advance(1);
    expect(logo()?.hidden).toBe(true);

    stitch.setShown(new Date(start + 600_500).toISOString());
    await advance(logoTickMs);
    expect(logo()?.hidden).toBe(false);

    stitch.setShown(new Date(Date.parse(bumper.startsAt) + 1000).toISOString());
    await update({ state: live(bumper, movieB) });
    await advance(logoTickMs);
    expect(logo()?.hidden).toBe(true);
  });

  it('shows an always logo on a filler program', async () => {
    const stitch = stitchEngine();
    stitch.setShown(new Date(Date.parse(bumper.startsAt) + 1000).toISOString());
    await renderChrome({
      channels: [summary('c1', 5, movieA)],
      channel: channelView({ logoUrl: 'api/v1/channels/c1/logo?v=1', logoMode: 'always' }),
      initial: { state: live(bumper, movieB), engine: stitch.engine, engineState: 'playing' },
    });
    fireEvent.load(stitch.overlay.querySelector('img.livetv-logo-loader') as Element);
    await advance(logoTickMs);
    expect(stitch.overlay.querySelector<HTMLImageElement>('img.livetv-logo')?.hidden).toBe(false);
  });

  it('keeps the old logo until a freshly signed one has loaded', async () => {
    const stitch = stitchEngine();
    const { api, queryClient } = await renderChrome({
      channels: [summary('c1', 5, movieA)],
      channel: channelView({ logoUrl: 'api/v1/channels/c1/logo?v=1&sig=old', logoMode: 'always' }),
      initial: { state: live(movieA), engine: stitch.engine, engineState: 'playing' },
    });
    fireEvent.load(stitch.overlay.querySelector('img.livetv-logo-loader') as Element);
    await settle();
    api.data.channel = channelView({ logoUrl: 'api/v1/channels/c1/logo?v=1&sig=new', logoMode: 'always' });
    await act(async () => {
      await queryClient.invalidateQueries({ queryKey: ['livetv', 'channel', 'c1'] });
    });
    await settle();
    const shown = () => stitch.overlay.querySelector('img.livetv-logo')?.getAttribute('src');
    expect(shown()).toBe('/base/api/v1/channels/c1/logo?v=1&sig=old');
    const loader = stitch.overlay.querySelector('img.livetv-logo-loader');
    expect(loader?.getAttribute('src')).toBe('/base/api/v1/channels/c1/logo?v=1&sig=new');
    fireEvent.load(loader as Element);
    await settle();
    expect(shown()).toBe('/base/api/v1/channels/c1/logo?v=1&sig=new');
    expect(stitch.overlay.querySelector('img.livetv-logo-loader')).toBeNull();
  });

  describe('subtitles', () => {
    class FakeTrack extends EventTarget {
      mode: TextTrackMode = 'disabled';
      activeCues: unknown[] = [];
      show(cues: unknown[]) {
        this.activeCues = cues;
        this.dispatchEvent(new Event('cuechange'));
      }
    }
    const fakes = new WeakMap<Element, FakeTrack>();
    const fakeOf = (element: Element): FakeTrack => {
      let fake = fakes.get(element);
      if (fake === undefined) {
        fake = new FakeTrack();
        fakes.set(element, fake);
      }
      return fake;
    };

    beforeAll(() => {
      Object.defineProperty(HTMLTrackElement.prototype, 'track', {
        configurable: true,
        get(this: HTMLTrackElement) {
          return fakeOf(this);
        },
      });
    });

    afterAll(() => {
      Reflect.deleteProperty(HTMLTrackElement.prototype, 'track');
    });

    const decision = (sessionId: string): DecideResponse => ({
      sessionId,
      mode: 'directPlay',
      reasons: [],
      streamUrl: `api/v1/files/${sessionId}`,
      subtitles: [],
      startPositionTicks: 0,
      audioTracks: [],
      subtitleTracks: [],
      audioStreamId: null,
      subtitleStreamId: 'sub',
      subtitleBurned: false,
    });

    function videoWithTrack() {
      const video = document.createElement('video');
      const track = document.createElement('track');
      track.kind = 'subtitles';
      track.dataset.streamId = 'sub';
      video.append(track);
      return { video, track: fakeOf(track) };
    }

    it('reads the cues of the new element after a swap', async () => {
      const first = videoWithTrack();
      const second = videoWithTrack();
      const stitch = stitchEngine({ video: first.video, decision: decision('s-1') });
      await renderChrome({
        channels: [summary('c1', 5, movieA)],
        initial: { state: live(movieA), engine: stitch.engine, engineState: 'playing' },
      });
      expect(first.track.mode).toBe('hidden');
      act(() => {
        first.track.show([{ text: 'First line' }]);
      });
      expect(text('.player-subtitles', stitch.overlay)).toBe('First line');

      act(() => {
        stitch.views.swap({ video: second.video, decision: decision('s-2') });
      });
      await settle();
      expect(second.track.mode).toBe('hidden');
      expect(text('.player-subtitles', stitch.overlay)).toBe('');
      act(() => {
        first.track.show([{ text: 'Stale line' }]);
        second.track.show([{ text: 'Second line' }]);
      });
      expect(text('.player-subtitles', stitch.overlay)).toBe('Second line');
      expect(stitch.overlay.querySelectorAll('.player-subtitles')).toHaveLength(1);
    });
  });

  it('navigates to the neighbour by number with buttons and keys, wrapping around', async () => {
    const channels = [summary('c1', 5, movieA), summary('c2', 2), summary('c3', 9)];
    const { router } = await renderChrome({ channels, at: 'c3', initial: { state: live(movieA), engine: null, engineState: 'playing' } });
    fireEvent.click(screen.getByRole('button', { name: 'Channel up' }));
    await settle();
    expect(router.state.location.pathname).toBe('/livetv/c2');
    fireEvent.click(screen.getByRole('button', { name: 'Channel down' }));
    await settle();
    expect(router.state.location.pathname).toBe('/livetv/c3');
    fireEvent.keyDown(chrome() as HTMLElement, { key: 'PageDown' });
    await settle();
    expect(router.state.location.pathname).toBe('/livetv/c1');
    fireEvent.keyDown(chrome() as HTMLElement, { key: 'ArrowUp' });
    await settle();
    expect(router.state.location.pathname).toBe('/livetv/c3');
  });

  it('leaves keys inside a button alone', async () => {
    const channels = [summary('c1', 5, movieA), summary('c2', 2)];
    const { router } = await renderChrome({ channels, initial: { state: live(movieA), engine: null, engineState: 'playing' } });
    fireEvent.keyDown(screen.getByRole('button', { name: 'Mute' }), { key: 'ArrowUp' });
    await settle();
    expect(router.state.location.pathname).toBe('/livetv/c1');
  });

  it('hides channel up and down with a single channel', async () => {
    await renderChrome({ channels: [summary('c1', 5, movieA)], initial: { state: live(movieA), engine: null, engineState: 'playing' } });
    expect(screen.queryByRole('button', { name: 'Channel up' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Channel down' })).toBeNull();
  });

  it('mutes through the engine and follows the auto-muted signal', async () => {
    const stitch = stitchEngine();
    await renderChrome({
      channels: [summary('c1', 5, movieA)],
      initial: { state: live(movieA), engine: stitch.engine, engineState: 'playing' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Mute' }));
    expect(stitch.muted).toEqual([true]);
    fireEvent.keyDown(chrome() as HTMLElement, { key: 'm' });
    expect(stitch.muted).toEqual([true, false]);
    expect(screen.getByRole('button', { name: 'Mute' })).not.toBeNull();
    expect(screen.queryByRole('status')).toBeNull();

    act(() => {
      stitch.overlay.dispatchEvent(new CustomEvent(stitchMutedEvent, { detail: { muted: true } }));
    });
    expect(screen.getByRole('status').textContent).toBe('The browser started the channel without sound. Select Unmute to hear it.');
    fireEvent.click(screen.getByRole('button', { name: 'Unmute' }));
    expect(stitch.muted).toEqual([true, false, false]);
    expect(screen.queryByRole('status')).toBeNull();
    expect(screen.getByRole('button', { name: 'Mute' })).not.toBeNull();
  });

  it('has no seek bar', async () => {
    const stitch = stitchEngine();
    await renderChrome({
      channels: [summary('c1', 5, movieA), summary('c2', 6)],
      initial: { state: live(movieA), engine: stitch.engine, engineState: 'playing' },
    });
    expect(document.querySelector('input[type=range]')).toBeNull();
    expect(screen.queryByRole('slider')).toBeNull();
  });
});
