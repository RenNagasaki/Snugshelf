import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { LiveTvPlayerPage, liveEngines, sampleIntervalMs, type LiveEngines } from '../pages/livetv-player';
import type { DeviceProfile } from '../player/deviceProfile';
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

function recorder(canGoLive = false) {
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
        setMuted: () => undefined,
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

function playFetch(...answers: (() => Response)[]) {
  const sent: Sent[] = [];
  const fetch = async (request: Request) => {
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

function renderPage(fetch: (request: Request) => Promise<Response>, engines?: LiveEngines) {
  const provided = services(fetch);
  const view = render(
    <ServicesProvider services={provided}>
      <QueryClientProvider client={new QueryClient()}>
      <LiveTvPlayerPage id="c1" deviceProfile={() => profile} {...(engines === undefined ? {} : { engines })} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return Object.assign(view, { provided });
}

const root = () => document.querySelector('.livetv-player');
const attr = (name: string) => root()?.getAttribute(name) ?? null;
const pageState = () => attr('data-page-state');

async function playingWith(play: ChannelPlayResponse, canGoLive = false) {
  const stitch = recorder(canGoLive);
  const live = recorder(canGoLive);
  const { sent, fetch } = playFetch(ok(play), ok(play));
  const view = renderPage(fetch, { clientStitching: stitch.factory, liveHls: live.factory });
  await waitFor(() => {
    expect(pageState()).toBe('playing');
  });
  const made = play.mode === 'liveHls' ? live.made : stitch.made;
  return { sent, view, stitch, live, made, provided: view.provided };
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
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
    render(
      <ServicesProvider services={services(fetch)}>
      <QueryClientProvider client={new QueryClient()}>
        <LiveTvPlayerPage id="c1" deviceProfile={nextProfile} engines={{ clientStitching: stitch.factory, liveHls: stitch.factory }} />
      </QueryClientProvider>
      </ServicesProvider>,
    );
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
  const buttons = () => Array.from(document.querySelectorAll('.livetv-player-controls button'), (b) => b.textContent);

  it('shows no control while starting and pause/resume in playing, buffering, timeshift and paused', async () => {
    const { made } = await playingWith(stitchPlay);
    const host = made[0]?.host;
    expect(buttons()).toEqual([]);
    for (const [state, expected] of [
      ['playing', ['Pause']],
      ['buffering', ['Pause']],
      ['timeshift', ['Pause']],
      ['paused', ['Resume']],
      ['ended', []],
    ] as const) {
      act(() => {
        host?.onState(state, 0);
      });
      expect({ state, buttons: buttons() }).toEqual({ state, buttons: expected });
    }
  });

  it('pause calls pause() and resume calls resume()', async () => {
    const { made } = await playingWith(stitchPlay);
    act(() => {
      made[0]?.host.onState('playing', 0);
    });
    fireEvent.click(screen.getByRole('button', { name: 'Pause' }));
    act(() => {
      made[0]?.host.onState('paused', 0);
    });
    fireEvent.click(screen.getByRole('button', { name: 'Resume' }));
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
    fireEvent.click(screen.getByRole('button', { name: 'Pause' }));
    expect(screen.getByRole('status').textContent).toBe('Starting timeshift …');
    act(() => {
      host?.onState('timeshift', 12_000);
    });
    expect(screen.queryByRole('status')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Back to live' }));
    expect(made[0]?.calls).toEqual(['start', 'pause', 'goLive']);
  });

  it('no "Back to live" in timeshift without canGoLive', async () => {
    const { made } = await playingWith(livePlay, false);
    act(() => {
      made[0]?.host.onState('timeshift', 12_000);
    });
    expect(buttons()).toEqual(['Pause']);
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
