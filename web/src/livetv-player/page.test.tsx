import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider, useParams } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { LiveTvPlayerPage, liveEngines, sampleIntervalMs, type LiveEngines } from '../pages/livetv-player';
import type { DeviceProfile } from '../player/deviceProfile';
import { formatTime } from '../livetv/time';
import { idleMs } from '../player/stageControls';
import { nowNextShowMs } from './LiveChrome';
import { LiveEngineUnavailable, type ChannelPlayResponse, type LiveEngine, type LiveEngineFactory, type LiveEngineHost } from './engine';

const profile = { containers: ['mp4'], video: [], audio: [], subtitles: { text: ['webvtt'], image: false } } as unknown as DeviceProfile;
const program = { id: 7, itemId: 'i1', title: 'Probe', role: 'content', startsAt: '2026-12-02T11:30:00Z', endsAt: '2026-12-02T12:30:00Z', inPointMs: 0, outPointMs: 3_600_000 } as const;
const serverTime = '2026-12-02T12:00:10.000Z';
const stitchPlay = { mode: 'clientStitching', stitch: { now: { serverTime, program, offsetMs: 1_810_000, next: null }, decision: {} } } as unknown as ChannelPlayResponse;
const itemlessStitchPlay: ChannelPlayResponse = {
  mode: 'clientStitching',
  stitch: { now: { serverTime, program: { ...program, itemId: null, role: 'fallback' }, offsetMs: 0, next: null }, decision: null, preloadLeadSeconds: 10 },
};
const livePlay: ChannelPlayResponse = { mode: 'liveHls', live: { viewerId: 'v1', url: '/live/c1/index.m3u8', profile: '1080p', serverTime } };

interface FakeEngine {
  readonly play: ChannelPlayResponse;
  readonly host: LiveEngineHost;
  readonly engine: LiveEngine;
  readonly calls: string[];
  shown: Date | null;
}

interface FakeOptions {
  readonly canGoLive?: boolean;
  readonly canSeek?: boolean;
  readonly range?: { readonly start: Date; readonly end: Date } | null;
}

function recorder(options: boolean | FakeOptions = false) {
  const { canGoLive = false, canSeek = false, range = null } = typeof options === 'boolean' ? { canGoLive: options } : options;
  const made: FakeEngine[] = [];
  const factory: LiveEngineFactory = (play, host) => {
    const calls: string[] = [];
    const fake: FakeEngine = {
      play,
      host,
      calls,
      shown: null,
      engine: {
        canGoLive,
        start: () => {
          calls.push('start');
          return Promise.resolve();
        },
        stop: () => {
          calls.push('stop');
          return Promise.resolve();
        },
        pause: () => {
          calls.push('pause');
        },
        resume: () => {
          calls.push('resume');
          return Promise.resolve();
        },
        goLive: () => {
          calls.push('goLive');
          return Promise.resolve();
        },
        setMuted: (muted) => {
          calls.push(`muted:${String(muted)}`);
        },
        setVolume: (volume) => {
          calls.push(`volume:${String(volume)}`);
        },
        canSeek,
        seekRange: () => range,
        seekTo: (at) => {
          calls.push(`seekTo:${at.toISOString()}`);
          return Promise.resolve();
        },
        pictureInPictureElement: () => null,
        shownAt: () => fake.shown,
      },
    };
    made.push(fake);
    return fake.engine;
  };
  return { made, factory };
}

interface Sent {
  readonly url: string;
  readonly body: unknown;
}

const channelList = [
  { id: 'c1', number: 5, name: 'Channel 5', logoUrl: null, ageRating: null, now: null, next: null, canEdit: false },
  { id: 'c2', number: 6, name: 'Channel 6', logoUrl: null, ageRating: null, now: null, next: null, canEdit: false },
];
let listedChannels: readonly (typeof channelList)[number][] = channelList;

/** GETs of the chrome, the heading and the programs list; everything else is a play request. */
function readAnswer(request: Request): Response {
  const url = new URL(request.url);
  const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });
  if (url.pathname === '/api/v1/channels') return json(listedChannels);
  const channel = /^\/api\/v1\/channels\/([^/]+)$/.exec(url.pathname);
  if (channel !== null) return json({ ...listedChannels.find((c) => c.id === channel[1]), logoUrl: null, logoMode: 'always', logoPosition: 'topRight' });
  if (url.pathname === '/api/v1/guide') return json([]);
  return new Response(null, { status: 404 });
}

function playFetch(...answers: (() => Response)[]) {
  const sent: Sent[] = [];
  const fetch = async (request: Request) => {
    if (request.method === 'GET') return readAnswer(request);
    sent.push({ url: request.url, body: await request.json() });
    const answer = answers[Math.min(sent.length, answers.length) - 1];
    if (answer === undefined) throw new Error('no answer');
    return answer();
  };
  return { sent, fetch };
}

const ok = (body: unknown) => () => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });
const problem = (status: number, code: string) => () =>
  new Response(JSON.stringify({ status, code, title: code }), { status, headers: { 'Content-Type': 'application/problem+json' } });

function services(fetch: (request: Request) => Promise<Response>): AppServices {
  const session = { subscribe: () => () => undefined, getState: () => ({ status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd1' }) } as unknown as AuthSession;
  return { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events: { subscribe: () => () => undefined } as unknown as EventHub };
}

function renderPage(fetch: (request: Request) => Promise<Response>, engines?: LiveEngines, deviceProfile: () => DeviceProfile = () => profile) {
  const provided = services(fetch);
  const rootRoute = createRootRoute({ component: () => <Outlet /> });
  const pageRoute = createRoute({
    getParentRoute: () => rootRoute,
    path: '/livetv/$id',
    component: function Page() {
      const { id = '' } = useParams({ strict: false });
      return <LiveTvPlayerPage id={id} deviceProfile={deviceProfile} {...(engines === undefined ? {} : { engines })} />;
    },
  });
  const listRoute = createRoute({ getParentRoute: () => rootRoute, path: '/livetv', component: () => null });
  const router = createRouter({
    routeTree: rootRoute.addChildren([pageRoute, listRoute]),
    history: createMemoryHistory({ initialEntries: ['/livetv/c1'] }),
  });
  const queries = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const view = render(
    <ServicesProvider services={provided}>
      <QueryClientProvider client={queries}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return Object.assign(view, { provided, router, queries });
}

const root = () => document.querySelector('.livetv-player');
const attr = (name: string) => root()?.getAttribute(name) ?? null;
const pageState = () => attr('data-page-state');

async function playingWith(play: ChannelPlayResponse, options: boolean | FakeOptions = false) {
  const stitch = recorder(options);
  const live = recorder(options);
  const { sent, fetch } = playFetch(ok(play), ok(play));
  const view = renderPage(fetch, { clientStitching: stitch.factory, liveHls: live.factory });
  await waitFor(() => {
    expect(pageState()).toBe('playing');
  });
  const made = play.mode === 'liveHls' ? live.made : stitch.made;
  return { sent, view, stitch, live, made, provided: view.provided, router: view.router };
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  listedChannels = channelList;
});

describe('LiveTvPlayerPage: play request and factory', () => {
  it('posts the device profile and UI language and mounts the stitch engine for clientStitching', async () => {
    const { sent, stitch, live, made } = await playingWith(stitchPlay);
    expect(sent).toEqual([{ url: 'http://test/api/v1/channels/c1/play', body: { deviceProfile: profile, uiLanguage: 'en' } }]);
    expect(live.made).toHaveLength(0);
    expect(stitch.made).toHaveLength(1);
    expect(made[0]?.play).toEqual(stitchPlay);
    expect(made[0]?.host.container).toBe(document.querySelector('.livetv-player-stage'));
    expect(made[0]?.calls).toEqual(['start']);
  });

  it('mounts the stitch engine for an item-less program with a null decision and plays, not gone', async () => {
    const { stitch, live } = await playingWith(itemlessStitchPlay);
    expect(live.made).toHaveLength(0);
    expect(stitch.made.map((m) => m.play)).toEqual([itemlessStitchPlay]);
    expect(pageState()).toBe('playing');
  });

  it('mounts the live HLS engine for liveHls', async () => {
    const { stitch, live } = await playingWith(livePlay);
    expect(stitch.made).toHaveLength(0);
    expect(live.made.map((m) => m.play)).toEqual([livePlay]);
  });

  it('shows "not available yet" when the shipped live HLS engine finds neither hls.js nor native HLS', async () => {
    for (const play of [livePlay]) {
      const { fetch } = playFetch(ok(play));
      renderPage(fetch, liveEngines);
      await waitFor(() => {
        expect(pageState()).toBe('unavailable');
      });
      expect(screen.getByRole('status').textContent).toBe('This channel cannot be played here yet.');
      cleanup();
    }
  });

  it('shows "not available yet" when start() rejects with LiveEngineUnavailable and stops that engine', async () => {
    const calls: string[] = [];
    const engine: LiveEngine = {
      canGoLive: false,
      start: () => Promise.reject(new LiveEngineUnavailable('later')),
      stop: () => {
        calls.push('stop');
        return Promise.resolve();
      },
      pause: () => undefined,
      resume: () => Promise.resolve(),
      goLive: () => Promise.resolve(),
      setMuted: () => undefined,
      setVolume: () => undefined,
      canSeek: false,
      seekRange: () => null,
      seekTo: () => Promise.resolve(),
      pictureInPictureElement: () => null,
      shownAt: () => null,
    };
    const { fetch } = playFetch(ok(stitchPlay));
    renderPage(fetch, { clientStitching: () => engine, liveHls: () => engine });
    await waitFor(() => {
      expect(pageState()).toBe('unavailable');
    });
    expect(calls).toEqual(['stop']);
  });
});

describe('LiveTvPlayerPage: engine host', () => {
  for (const play of [stitchPlay, livePlay]) {
    it(`carries the channel, the app services and the sent play body (${play.mode})`, async () => {
      const { sent, made, provided } = await playingWith(play);
      const host = made[0]?.host;
      expect(host?.channelId).toBe('c1');
      expect(host?.services).toBe(provided);
      expect(sent.map((s) => s.body)).toEqual([{ deviceProfile: profile, uiLanguage: 'en' }]);
      expect(host?.playRequest).toEqual(sent[0]?.body);
    });
  }

  it('hands the second round the body of the second play request after revoked', async () => {
    const secondProfile = { ...profile, containers: ['webm'] } as unknown as DeviceProfile;
    const profiles = [profile, secondProfile];
    const nextProfile = () => profiles.shift() ?? secondProfile;
    const stitch = recorder();
    const { sent, fetch } = playFetch(ok(stitchPlay), ok(stitchPlay));
    renderPage(fetch, { clientStitching: stitch.factory, liveHls: stitch.factory }, nextProfile);
    await waitFor(() => {
      expect(stitch.made).toHaveLength(1);
    });
    act(() => {
      stitch.made[0]?.host.onEnded('revoked');
    });
    await waitFor(() => {
      expect(stitch.made).toHaveLength(2);
    });
    expect(sent.map((s) => s.body)).toEqual([
      { deviceProfile: profile, uiLanguage: 'en' },
      { deviceProfile: secondProfile, uiLanguage: 'en' },
    ]);
    expect(stitch.made[0]?.host.playRequest).toEqual(sent[0]?.body);
    expect(stitch.made[1]?.host.playRequest).toEqual(sent[1]?.body);
  });
});

describe('LiveTvPlayerPage: refused play request', () => {
  const cases: readonly { status: number; code: string; state: string; role: 'status' | 'alert'; text: string; retry: boolean }[] = [
    { status: 501, code: 'request.not_implemented', state: 'unavailable', role: 'status', text: 'This channel cannot be played here yet.', retry: false },
    { status: 404, code: 'channel.not_found', state: 'gone', role: 'alert', text: 'This channel is gone or you cannot see it any more.', retry: false },
    { status: 503, code: 'channel.schedule_pending', state: 'pending', role: 'status', text: 'No program is set for this time yet. Try again in a moment.', retry: true },
    {
      status: 429,
      code: 'playback.limit_reached',
      state: 'limit',
      role: 'alert',
      text: 'The playback limit is reached. Stop another playback or wait until it pauses for a while.',
      retry: false,
    },
    { status: 429, code: 'livetv.capacity', state: 'limit', role: 'alert', text: 'No more channels can run right now. Try again later.', retry: false },
    { status: 409, code: 'livetv.bitrate_limit', state: 'bitrate', role: 'alert', text: 'This channel has no quality that fits your bandwidth limit.', retry: false },
    { status: 500, code: 'server.internal_error', state: 'failed', role: 'alert', text: 'An error occurred on the server.', retry: true },
  ];

  for (const c of cases) {
    it(`${String(c.status)} ${c.code} -> ${c.state}`, async () => {
      const { factory, made } = recorder();
      const { fetch } = playFetch(problem(c.status, c.code));
      renderPage(fetch, { clientStitching: factory, liveHls: factory });
      await waitFor(() => {
        expect(pageState()).toBe(c.state);
      });
      expect(screen.getByRole(c.role).textContent).toBe(c.text);
      expect(screen.queryByRole('button', { name: 'Try again' }) !== null).toBe(c.retry);
      expect(made).toHaveLength(0);
    });
  }

  it('retries a pending schedule with a second play request', async () => {
    const { factory, made } = recorder();
    const { sent, fetch } = playFetch(problem(503, 'channel.schedule_pending'), ok(stitchPlay));
    renderPage(fetch, { clientStitching: factory, liveHls: factory });
    fireEvent.click(await screen.findByRole('button', { name: 'Try again' }));
    await waitFor(() => {
      expect(pageState()).toBe('playing');
    });
    expect(sent).toHaveLength(2);
    expect(made).toHaveLength(1);
  });

  it('shows the network text when the request fails', async () => {
    const { factory } = recorder();
    renderPage(() => Promise.reject(new TypeError('offline')), { clientStitching: factory, liveHls: factory });
    await waitFor(() => {
      expect(pageState()).toBe('failed');
    });
    expect(screen.getByRole('alert').textContent).toBe('The server cannot be reached. Check the connection and reload the page.');
  });
});

describe('LiveTvPlayerPage: engine end and errors', () => {
  const ends = [
    { reason: 'gone', state: 'gone', role: 'alert', text: 'This channel is gone or you cannot see it any more.' },
    { reason: 'stopped', state: 'ended', role: 'status', text: 'Watching this channel was stopped.' },
    { reason: 'replaced', state: 'ended', role: 'status', text: 'Another playback took over on this device.' },
    { reason: 'limit', state: 'ended', role: 'status', text: 'The playback limit is reached. Stop another playback, then try again.' },
  ] as const;

  for (const e of ends) {
    it(`onEnded(${e.reason}) -> ${e.state}`, async () => {
      const { made, sent } = await playingWith(stitchPlay);
      act(() => {
        made[0]?.host.onEnded(e.reason);
      });
      expect(pageState()).toBe(e.state);
      expect(screen.getByRole(e.role).textContent).toBe(e.text);
      expect(sent).toHaveLength(1);
    });
  }

  it('revoked plays again exactly once, the second revoked ends the page', async () => {
    const { made, sent } = await playingWith(stitchPlay);
    act(() => {
      made[0]?.host.onEnded('revoked');
    });
    await waitFor(() => {
      expect(made).toHaveLength(2);
    });
    await waitFor(() => {
      expect(pageState()).toBe('playing');
    });
    expect(made[0]?.calls).toEqual(['start', 'stop']);
    expect(made[1]?.calls).toEqual(['start']);
    act(() => {
      made[1]?.host.onEnded('revoked');
    });
    expect(pageState()).toBe('ended');
    expect(screen.getByRole('status').textContent).toBe('Your sign-in has ended. Please sign in again.');
    expect(sent).toHaveLength(2);
    expect(made).toHaveLength(2);
  });

  it('ignores callbacks of a replaced engine', async () => {
    const { made } = await playingWith(stitchPlay);
    act(() => {
      made[0]?.host.onEnded('revoked');
    });
    await waitFor(() => {
      expect(made).toHaveLength(2);
    });
    act(() => {
      made[0]?.host.onEnded('stopped');
      made[0]?.host.onState('timeshift', 5_000);
    });
    await waitFor(() => {
      expect(pageState()).toBe('playing');
    });
    expect(attr('data-engine-state')).toBe('starting');
  });

  it('onError shows the text of the code, an unknown code the generic text', async () => {
    const { made } = await playingWith(stitchPlay);
    act(() => {
      made[0]?.host.onError('livetv.capacity');
    });
    expect(screen.getByRole('alert').textContent).toBe('No more channels can run right now. Try again later.');
    act(() => {
      made[0]?.host.onError('engine.unknown_thing');
    });
    expect(screen.getByRole('alert').textContent).toBe('The channel could not be played. Try again.');
  });
});

describe('LiveTvPlayerPage: controls', () => {
  const names = (selector: string) => Array.from(document.querySelectorAll(selector), (b) => b.getAttribute('aria-label') ?? b.textContent);
  const barButtons = () => names('.player-stage .player-bar button');
  const views = ['In page', 'Browser window', ...(typeof HTMLElement.prototype.requestFullscreen === 'function' ? ['Full screen'] : [])];
  const bar = () => document.querySelector<HTMLElement>('.player-bar') ?? document.body;
  const stage = () => document.querySelector<HTMLElement>('.player-stage');
  const withProgram = (fake: FakeEngine | undefined, shown: string) => {
    if (fake === undefined) throw new Error('no engine');
    fake.shown = new Date(shown);
    act(() => {
      fake.host.onProgram({ program, next: null });
      fake.host.onState('playing', 0);
    });
  };

  it('shows only the top bar and the view group while starting', async () => {
    await playingWith(stitchPlay);
    expect(attr('data-engine-state')).toBe('starting');
    expect(names('.player-top a')).toEqual(['Back to Live TV']);
    expect(barButtons()).toEqual(views);
    expect(document.querySelector('.player-seek')).toBeNull();
    expect(document.querySelector('.player-progress')).toBeNull();
    expect(document.querySelector('.player-big-play')).toBeNull();
  });

  it('shows the top bar and the view group with the notice for a refused play', async () => {
    const { factory } = recorder();
    const { fetch } = playFetch(problem(503, 'channel.schedule_pending'));
    renderPage(fetch, { clientStitching: factory, liveHls: factory });
    await waitFor(() => {
      expect(pageState()).toBe('pending');
    });
    expect(barButtons()).toEqual(views);
    expect(stage()?.querySelector('.livetv-player-notice')).toBeNull();
    expect(document.querySelector('.livetv-player-notice')?.textContent).toBe('No program is set for this time yet. Try again in a moment.Try again');
  });

  it('client stitching: shared controls with progress, channel buttons and programs, no seek, quality or tracks', async () => {
    const { made } = await playingWith(stitchPlay);
    withProgram(made[0], '2026-12-02T12:00:00.000Z');
    await waitFor(() => {
      expect(barButtons()).toEqual(['Pause', 'Channel down', 'Channel up', 'Mute', 'Show now and next', 'Programs', ...views]);
    });
    expect(document.querySelector('.player-seek')).toBeNull();
    const progress = document.querySelector<HTMLProgressElement>('.player-progress');
    expect(progress?.value).toBe(0.5);
    expect(document.querySelector('.player-top .livetv-badge')?.textContent).toBe('Live');
    expect(document.querySelector('.player-heading strong')?.textContent).toBe('Probe');
    expect(document.querySelector('.player-heading span')?.textContent).toBe(
      `Channel 5 · ${formatTime(program.startsAt, 'en')} - ${formatTime(program.endsAt, 'en')}`,
    );
    expect(screen.getByRole('heading', { level: 1 }).textContent).toBe('Channel 5');
    expect(screen.getByRole('heading', { level: 2 }).textContent).toBe('Probe');
    fireEvent.click(within(bar()).getByRole('button', { name: 'Mute' }));
    expect(made[0]?.calls).toEqual(['start', 'muted:true']);
  });

  it('live HLS: seek bar over the seek range, +/-10 s and ArrowLeft seek through the engine', async () => {
    const range = { start: new Date('2026-12-02T11:30:00.000Z'), end: new Date('2026-12-02T12:00:10.000Z') };
    const { made } = await playingWith(livePlay, { canGoLive: true, canSeek: true, range });
    withProgram(made[0], '2026-12-02T12:00:00.000Z');
    const seek = await waitFor(() => {
      const element = document.querySelector<HTMLInputElement>('.player-seek');
      if (element === null) throw new Error('no seek bar');
      return element;
    });
    expect({ min: seek.min, max: seek.max, value: seek.value }).toEqual({ min: '0', max: '1810', value: '1800' });
    expect(barButtons().slice(0, 3)).toEqual(['Pause', 'Back 10 seconds', 'Forward 10 seconds']);
    fireEvent.change(seek, { target: { value: '30' } });
    fireEvent.click(within(bar()).getByRole('button', { name: 'Back 10 seconds' }));
    fireEvent.keyDown(stage() as HTMLElement, { key: 'ArrowRight' });
    expect(made[0]?.calls).toEqual(['start', 'seekTo:2026-12-02T11:30:30.000Z', 'seekTo:2026-12-02T11:59:50.000Z', 'seekTo:2026-12-02T12:00:10.000Z']);
  });

  it('a keyboard seek on a fractional position seeks once (no second seek back from the change event)', async () => {
    const range = { start: new Date('2026-12-02T11:30:00.000Z'), end: new Date('2026-12-02T12:00:10.000Z') };
    const { made } = await playingWith(livePlay, { canGoLive: true, canSeek: true, range });
    withProgram(made[0], '2026-12-02T12:00:00.400Z');
    const seek = await waitFor(() => {
      const element = document.querySelector<HTMLInputElement>('.player-seek');
      if (element === null) throw new Error('no seek bar');
      return element;
    });
    // One key (Home) fires input and then change; by then the browser has put the step-aligned position back
    // (jsdom keeps fractional range values, so the test sets it). That change must not seek back.
    fireEvent.input(seek, { target: { value: '0' } });
    fireEvent.change(seek, { target: { value: '1800' } });
    expect(made[0]?.calls).toEqual(['start', 'seekTo:2026-12-02T11:30:00.000Z']);
  });

  it('pause and resume go through the bar button', async () => {
    const { made } = await playingWith(stitchPlay);
    act(() => {
      made[0]?.host.onState('playing', 0);
    });
    fireEvent.click(within(bar()).getByRole('button', { name: 'Pause' }));
    act(() => {
      made[0]?.host.onState('paused', 0);
    });
    fireEvent.click(within(bar()).getByRole('button', { name: 'Play' }));
    expect(made[0]?.calls).toEqual(['start', 'pause', 'resume']);
    expect(screen.queryByRole('status')).toBeNull();
  });

  it('"Back to live" appears only in timeshift with canGoLive and calls goLive()', async () => {
    const { made } = await playingWith(livePlay, true);
    const host = made[0]?.host;
    act(() => {
      host?.onState('playing', 0);
    });
    expect(screen.queryByRole('button', { name: 'Back to live' })).toBeNull();
    fireEvent.click(within(bar()).getByRole('button', { name: 'Pause' }));
    expect(screen.getByRole('status').textContent).toBe('Starting timeshift …');
    act(() => {
      host?.onState('timeshift', 12_000);
    });
    expect(screen.queryByRole('status')).toBeNull();
    fireEvent.click(within(bar()).getByRole('button', { name: 'Back to live' }));
    expect(made[0]?.calls).toEqual(['start', 'pause', 'goLive']);
  });

  it('no "Back to live" in timeshift without canGoLive', async () => {
    const { made } = await playingWith(livePlay, false);
    act(() => {
      made[0]?.host.onState('timeshift', 12_000);
    });
    expect(screen.queryByRole('button', { name: 'Back to live' })).toBeNull();
    expect(barButtons()[0]).toBe('Pause');
  });

  it('now/next follows the controls: open after tune-in, with movement, on i and the info button, closed once they idle', async () => {
    const { made } = await playingWith(stitchPlay);
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    withProgram(made[0], '2026-12-02T12:00:00.000Z');
    const isOpen = () => document.querySelector('.livetv-nownext-overlay')?.classList.contains('is-open') ?? null;
    const advance = (ms: number) => {
      act(() => {
        vi.advanceTimersByTime(ms);
      });
    };
    fireEvent.pointerMove(stage() as HTMLElement);
    expect(isOpen()).toBe(true);
    advance(nowNextShowMs);
    expect(isOpen()).toBe(false);

    fireEvent.mouseEnter(stage() as HTMLElement);
    fireEvent.pointerMove(stage() as HTMLElement);
    expect(isOpen()).toBe(true);
    advance(idleMs);
    expect(isOpen()).toBe(false);

    fireEvent.keyDown(stage() as HTMLElement, { key: 'i' });
    expect(isOpen()).toBe(true);
    advance(nowNextShowMs);
    expect(isOpen()).toBe(false);

    const info = within(bar()).getByRole('button', { name: 'Show now and next' });
    act(() => {
      info.focus();
    });
    fireEvent.click(info);
    expect(isOpen()).toBe(true);
    advance(nowNextShowMs);
    expect(document.activeElement).toBe(info);
    expect(isOpen()).toBe(false);
  });

  it('programs button: in page view it focuses the card, outside page view it opens the overlay, back to page closes it', async () => {
    const scrolled: Element[] = [];
    Object.defineProperty(Element.prototype, 'scrollIntoView', {
      value: function (this: Element) {
        scrolled.push(this);
      },
      configurable: true,
      writable: true,
    });
    try {
      const { made } = await playingWith(stitchPlay);
      withProgram(made[0], '2026-12-02T12:00:00.000Z');
      const button = await waitFor(() => within(bar()).getByRole('button', { name: 'Programs' }));
      const card = screen.getByRole('complementary', { name: 'List: Programs' });
      expect({ expanded: button.getAttribute('aria-expanded'), controls: button.getAttribute('aria-controls') }).toEqual({ expanded: null, controls: card.id });
      fireEvent.click(button);
      expect(document.activeElement).toBe(card);
      expect(scrolled).toEqual([card]);
      expect(stage()?.querySelector('.player-queue')).toBeNull();

      fireEvent.click(within(bar()).getByRole('button', { name: 'Browser window' }));
      expect(screen.queryByRole('complementary', { name: 'List: Programs' })).toBeNull();
      fireEvent.click(button);
      const overlay = within(stage() as HTMLElement).getByRole('region', { name: 'List: Programs' });
      expect({ expanded: button.getAttribute('aria-expanded'), controls: button.getAttribute('aria-controls') }).toEqual({ expanded: 'true', controls: overlay.id });
      expect(within(overlay).queryAllByRole('heading')).toEqual([]);
      expect(overlay.querySelector('.player-queue-names > :nth-child(2)')?.tagName).toBe('STRONG');

      fireEvent.click(within(bar()).getByRole('button', { name: 'In page' }));
      expect(stage()?.querySelector('.player-queue')).toBeNull();
      expect(screen.getByRole('complementary', { name: 'List: Programs' })).toBeDefined();
      fireEvent.click(within(bar()).getByRole('button', { name: 'Browser window' }));
      expect(stage()?.querySelector('.player-queue')).toBeNull();
      expect(button.getAttribute('aria-expanded')).toBe('false');
    } finally {
      Reflect.deleteProperty(Element.prototype, 'scrollIntoView');
    }
  });

  it('keeps the stage and the window view across a channel change; the new round starts clean', async () => {
    const stitch = recorder();
    const plays: string[] = [];
    let release: () => void = () => undefined;
    const held = new Promise<void>((resolve) => {
      release = resolve;
    });
    const fetch = async (request: Request) => {
      if (request.method === 'GET') return readAnswer(request);
      plays.push(new URL(request.url).pathname);
      if (plays.length > 1) await held;
      return ok(stitchPlay)();
    };
    const { router } = renderPage(fetch, { clientStitching: stitch.factory, liveHls: stitch.factory });
    await waitFor(() => {
      expect(stitch.made).toHaveLength(1);
    });
    const first = stitch.made[0];
    if (first === undefined) throw new Error('no engine');
    first.shown = new Date('2026-12-02T12:00:00.000Z');
    act(() => {
      first.host.onProgram({ program, next: null });
      first.host.onState('playing', 0);
      first.host.onFirstFrame(new Date());
    });
    expect(attr('data-first-frame-at')).not.toBeNull();
    expect(document.querySelector('.livetv-chrome')?.getAttribute('data-program-id')).toBe('7');
    const stageBefore = stage();
    fireEvent.click(within(bar()).getByRole('button', { name: 'Browser window' }));
    expect(document.documentElement.classList.contains('player-window-open')).toBe(true);

    await waitFor(() => {
      expect(within(bar()).getByRole('button', { name: 'Channel up' })).toBeDefined();
    });
    fireEvent.click(within(bar()).getByRole('button', { name: 'Channel up' }));
    await waitFor(() => {
      expect(attr('data-channel-id')).toBe('c2');
    });
    expect({ page: pageState(), engine: attr('data-engine-state'), firstFrame: attr('data-first-frame-at'), shown: attr('data-shown-at') }).toEqual({
      page: 'loading',
      engine: null,
      firstFrame: null,
      shown: null,
    });
    expect(document.querySelector('.livetv-chrome')).toBeNull();
    expect(stage()).toBe(stageBefore);
    expect(document.documentElement.classList.contains('player-window-open')).toBe(true);
    expect(first.calls).toEqual(['start', 'stop']);

    release();
    await waitFor(() => {
      expect(stitch.made).toHaveLength(2);
    });
    expect(plays).toEqual(['/api/v1/channels/c1/play', '/api/v1/channels/c2/play']);
    expect(stitch.made[1]?.host.channelId).toBe('c2');
    expect(stage()).toBe(stageBefore);
    expect(attr('data-engine-state')).toBe('starting');
    expect(router.state.location.pathname).toBe('/livetv/c2');
    expect(document.documentElement.classList.contains('player-window-open')).toBe(true);
  });
});

describe('LiveTvPlayerPage: channel keys', () => {
  const threeChannels = [...channelList, { id: 'c3', number: 7, name: 'Channel 7', logoUrl: null, ageRating: null, now: null, next: null, canEdit: false }];
  const bar = () => document.querySelector<HTMLElement>('.player-bar') ?? document.body;
  const stage = () => document.querySelector<HTMLElement>('.player-stage') as HTMLElement;
  const barButtons = () => Array.from(document.querySelectorAll('.player-stage .player-bar button'), (b) => b.getAttribute('aria-label') ?? b.textContent);
  const views = ['In page', 'Browser window', ...(typeof HTMLElement.prototype.requestFullscreen === 'function' ? ['Full screen'] : [])];

  async function playingOnC1() {
    const playing = await playingWith(stitchPlay);
    act(() => {
      playing.made[0]?.host.onState('playing', 0);
    });
    return playing;
  }

  it.each([
    { key: 'ArrowUp', target: '/livetv/c2' },
    { key: 'PageUp', target: '/livetv/c2' },
    { key: 'ArrowDown', target: '/livetv/c3' },
    { key: 'PageDown', target: '/livetv/c3' },
  ])('$key on the stage tunes to $target (channel 5 of 5, 6, 7)', async ({ key, target }) => {
    listedChannels = threeChannels;
    const { router } = await playingOnC1();
    await waitFor(() => {
      expect(within(bar()).getByRole('button', { name: 'Channel down' })).toBeDefined();
    });
    fireEvent.keyDown(stage(), { key });
    await waitFor(() => {
      expect(router.state.location.pathname).toBe(target);
    });
    expect(attr('data-channel-id')).toBe(target.slice('/livetv/'.length));
  });

  it('a channel key on a bar button is left to the button', async () => {
    listedChannels = threeChannels;
    const { router } = await playingOnC1();
    const mute = await waitFor(() => within(bar()).getByRole('button', { name: 'Mute' }));
    await waitFor(() => {
      expect(within(bar()).getByRole('button', { name: 'Channel up' })).toBeDefined();
    });
    fireEvent.keyDown(mute, { key: 'ArrowUp' });
    fireEvent.keyDown(stage(), { key: 'PageDown' });
    await waitFor(() => {
      expect(router.state.location.pathname).toBe('/livetv/c3');
    });
    expect(router.history.length).toBe(2);
  });

  it('a single channel shows no channel buttons and channel keys stay on it', async () => {
    listedChannels = channelList.slice(0, 1);
    const { router, view } = await playingOnC1();
    await waitFor(() => {
      expect(view.queries.getQueryData(['livetv', 'channels'])).toEqual(listedChannels);
    });
    await waitFor(() => {
      expect(barButtons()).toEqual(['Pause', 'Mute', 'Show now and next', 'Programs', ...views]);
    });
    expect(within(bar()).queryByRole('button', { name: 'Channel up' })).toBeNull();
    expect(within(bar()).queryByRole('button', { name: 'Channel down' })).toBeNull();
    fireEvent.keyDown(stage(), { key: 'ArrowUp' });
    fireEvent.keyDown(stage(), { key: 'PageDown' });
    expect(router.state.location.pathname).toBe('/livetv/c1');
    expect(router.history.length).toBe(1);
  });
});

describe('LiveTvPlayerPage: measurement attributes', () => {
  const names = ['data-shown-at', 'data-sampled-at', 'data-first-frame-at', 'data-play-requested-at'] as const;
  const group = () => Object.fromEntries(names.map((n) => [n, attr(n)]));

  it('writes the four attributes together, corrected by the serverTime offset', async () => {
    vi.useFakeTimers({ toFake: ['Date', 'setInterval', 'clearInterval'] });
    const t0 = Date.parse('2026-12-02T12:00:00.000Z');
    vi.setSystemTime(t0);
    const { made } = await playingWith(stitchPlay);
    const fake = made[0];
    if (fake === undefined) throw new Error('no engine');
    expect(group()).toEqual({ 'data-shown-at': null, 'data-sampled-at': null, 'data-first-frame-at': null, 'data-play-requested-at': null });

    const changes: string[][] = [];
    const observer = new MutationObserver((records) => changes.push(records.map((r) => r.attributeName ?? '').sort()));
    const element = root();
    if (element === null) throw new Error('no root');
    observer.observe(element, { attributes: true, attributeFilter: [...names] });

    vi.setSystemTime(t0 + 1_000);
    fake.shown = new Date('2026-12-02T12:00:09.400Z');
    act(() => {
      fake.host.onFirstFrame(new Date(t0 + 1_000));
    });
    await Promise.resolve();
    expect(group()).toEqual({
      'data-shown-at': '2026-12-02T12:00:09.400Z',
      'data-sampled-at': '2026-12-02T12:00:11.000Z',
      'data-first-frame-at': '2026-12-02T12:00:11.000Z',
      'data-play-requested-at': '2026-12-02T12:00:10.000Z',
    });

    fake.shown = new Date('2026-12-02T12:00:09.650Z');
    act(() => {
      vi.advanceTimersByTime(sampleIntervalMs);
    });
    expect(group()).toEqual({
      'data-shown-at': '2026-12-02T12:00:09.650Z',
      'data-sampled-at': '2026-12-02T12:00:11.250Z',
      'data-first-frame-at': '2026-12-02T12:00:11.000Z',
      'data-play-requested-at': '2026-12-02T12:00:10.000Z',
    });
    await Promise.resolve();
    observer.disconnect();
    expect(changes).toEqual([[...names].sort(), ['data-sampled-at', 'data-shown-at']]);
  });
});

describe('LiveTvPlayerPage: unmount', () => {
  it('stops the engine on unmount and only then', async () => {
    const { made, view } = await playingWith(stitchPlay);
    act(() => {
      made[0]?.host.onState('playing', 0);
    });
    expect(made[0]?.calls).toEqual(['start']);
    view.unmount();
    expect(made[0]?.calls).toEqual(['start', 'stop']);
  });
});
