import i18n from 'i18next';
import type { HlsConfig, LoadPolicy } from 'hls.js';
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import type { components } from '../api/schema.gen';
import type { AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { liveHlsConfig, retryUnless4xx, type HlsErrorData, type LiveFragment, type LiveHlsLike, type LiveHlsModule, type LiveLevelDetails } from '../player/hls';
import { LiveEngineUnavailable, type ChannelPlayResponse, type LiveEndReason, type LiveEngine, type LiveEngineHost, type LiveEngineState, type LiveProgramState, type ProgramView } from './engine';
import { liveHlsEngineFactory, noticeMs, parseLivePlaylist, positionOf, type LiveVideoLike } from './liveHls';

type SessionView = components['schemas']['SessionView'];
type SessionEndReason = components['schemas']['SessionEndReason'];

const base = Date.parse('2026-12-02T12:00:00.000Z');
const iso = (ms: number) => new Date(ms).toISOString();
const origin = 'http://test';
const liveUrl = 'api/v1/live/c1/tok/p180/live.m3u8';
const shiftUrl = 'api/v1/live/c1/tok/shift/abc/live.m3u8';
const viewer = `${origin}/api/v1/live/c1/viewers/v1`;
const livePlay: ChannelPlayResponse = { mode: 'liveHls', live: { viewerId: 'v1', url: liveUrl, profile: 'p180', serverTime: iso(base) } };

/** A playlist of `count` segments of `seconds` from `firstAt`, as `LivePlaylist.Render` writes it. */
function playlist(firstAt: number, count = 6, seconds = 6): string {
  const lines = ['#EXTM3U', '#EXT-X-VERSION:7', `#EXT-X-TARGETDURATION:${String(seconds)}`, '#EXT-X-MEDIA-SEQUENCE:100', '#EXT-X-MAP:URI="h1/init.mp4"'];
  for (let i = 0; i < count; i++) {
    lines.push(`#EXT-X-PROGRAM-DATE-TIME:${iso(firstAt + i * seconds * 1000)}`, `#EXTINF:${seconds.toFixed(3)},`, `seg/${String(100 + i)}.m4s`);
  }
  return `${lines.join('\n')}\n`;
}

/** The fragments hls.js reports for `playlist(firstAt, count, seconds)`, media time from `start`. */
function fragments(firstAt: number, start: number, count = 6, seconds = 6): LiveLevelDetails {
  const list: LiveFragment[] = [];
  for (let i = 0; i < count; i++) list.push({ start: start + i * seconds, duration: seconds, programDateTime: firstAt + i * seconds * 1000 });
  return { fragments: list };
}

const program1: ProgramView = { id: 1, itemId: 'i1', title: 'One', role: 'content', startsAt: iso(base - 60_000), endsAt: iso(base + 5000), inPointMs: 0, outPointMs: 65_000 };
const program2: ProgramView = { id: 2, itemId: 'i2', title: 'Two', role: 'content', startsAt: iso(base + 5000), endsAt: iso(base + 65_000), inPointMs: 0, outPointMs: 60_000 };
const activeSession: SessionView = { id: 's1', itemId: 'i1', mode: 'live', state: 'active' };
const endedSession = (endReason: SessionEndReason): SessionView => ({ ...activeSession, state: 'ended', endReason });

const json = (body: unknown, status = 200) => () => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const problem = (status: number, code: string) => () =>
  new Response(JSON.stringify({ status, code, title: code }), { status, headers: { 'Content-Type': 'application/problem+json' } });
const m3u8 = (body: string) => () => new Response(body, { status: 200, headers: { 'Content-Type': 'application/vnd.apple.mpegurl' } });
const noContent = () => new Response(null, { status: 204 });

type Answer = () => Response | Promise<Response>;

interface Sent {
  readonly method: string;
  readonly url: string;
  /** Filled once the body is read; the entry is recorded in call order. */
  body: unknown;
  readonly keepalive: boolean;
}

/** Fake server behind `fetch`: answers per method and path (the last answer of a route repeats), records every request. */
function fakeServer() {
  const sent: Sent[] = [];
  const routes = new Map<string, Answer[]>();
  const on = (method: string, path: string, ...answers: Answer[]) => {
    routes.set(`${method} ${path}`, answers);
  };
  on('GET', `/${liveUrl}`, m3u8(playlist(base - 18_000)));
  on('GET', '/api/v1/channels/c1/now', json({ serverTime: iso(base), program: program1, offsetMs: 60_000, next: program2 }));
  on('GET', '/api/v1/channels/c1', json({ id: 'c1' }));
  on('POST', '/api/v1/live/c1/viewers/v1/progress', json(activeSession));
  on('DELETE', '/api/v1/live/c1/viewers/v1', noContent);
  const fetch = async (request: Request): Promise<Response> => {
    const entry: Sent = { method: request.method, url: request.url, body: undefined, keepalive: request.keepalive };
    sent.push(entry);
    const raw = request.method === 'GET' ? '' : await request.text();
    if (raw !== '') entry.body = JSON.parse(raw) as unknown;
    const answers = routes.get(`${request.method} ${new URL(request.url).pathname}`);
    if (answers === undefined || answers.length === 0) return new Response(null, { status: 500 });
    const answer = answers.length > 1 ? answers.shift() : answers[0];
    if (answer === undefined) return new Response(null, { status: 500 });
    return answer();
  };
  return { sent, on, fetch };
}

/** `<video>` stand-in: media time, seeks, playback and events by hand. */
class FakeVideo implements LiveVideoLike {
  time = 0;
  readonly seeks: number[] = [];
  muted = false;
  volume = 1;
  paused = true;
  seeking = false;
  /** Native HLS: the seekable media range, null = none. */
  seekableRange: [number, number] | null = null;
  plays = 0;
  pauses = 0;
  removed = false;
  nativeHls = false;
  startDate = Number.NaN;
  /** Name of the `DOMException` the next `play()` calls reject with; null plays. */
  refusePlay: string | null = null;
  readonly attributes = new Map<string, string>();
  private readonly listeners = new Map<string, Set<() => void>>();

  get currentTime() {
    return this.time;
  }
  set currentTime(value: number) {
    this.seeks.push(value);
    this.time = value;
  }
  play() {
    this.plays += 1;
    if (this.refusePlay !== null) return Promise.reject(new DOMException('refused', this.refusePlay));
    this.paused = false;
    return Promise.resolve();
  }
  pause() {
    this.pauses += 1;
    this.paused = true;
  }
  load() {
    return undefined;
  }
  setAttribute(name: string, value: string) {
    this.attributes.set(name, value);
  }
  removeAttribute(name: string) {
    this.attributes.delete(name);
  }
  remove() {
    this.removed = true;
  }
  canPlayType(type: string) {
    return this.nativeHls && type === 'application/vnd.apple.mpegurl' ? 'maybe' : '';
  }
  getStartDate = () => new Date(this.startDate);
  get seekable() {
    const range = this.seekableRange;
    return { length: range === null ? 0 : 1, start: () => range?.[0] ?? 0, end: () => range?.[1] ?? 0 };
  }
  addEventListener(type: string, listener: () => void) {
    if (!this.listeners.has(type)) this.listeners.set(type, new Set());
    this.listeners.get(type)?.add(listener);
  }
  removeEventListener(type: string, listener: () => void) {
    this.listeners.get(type)?.delete(listener);
  }
  fire(type: string) {
    for (const listener of [...(this.listeners.get(type) ?? [])]) listener();
  }
}

interface FakeHls {
  readonly config: Partial<HlsConfig>;
  source: string | undefined;
  attached: boolean;
  readonly startLoads: number[];
  destroyed: boolean;
  playingDate: Date | null;
  levelLoaded(details: LiveLevelDetails): void;
  levelUpdated(details: LiveLevelDetails): void;
  mediaAttached(): void;
  error(data: HlsErrorData): void;
}

/**
 * hls.js stand-in: records config, source and `startLoad`; `levelLoaded`, `mediaAttached` and `error` emit the events.
 * By default the media attaches at once; `attachLater` leaves it to the test, as WebKit does on a reused element.
 */
function fakeHlsModule(supported: boolean) {
  const instances: FakeHls[] = [];
  const control = { attachLater: false };
  const module: LiveHlsModule = {
    isSupported: () => supported,
    create: (config) => {
      const listeners = new Map<string, ((event: string, data?: unknown) => void)[]>();
      const emit = (event: string, data?: unknown) => {
        for (const listener of listeners.get(event) ?? []) listener(event, data);
      };
      const record: FakeHls = {
        config,
        source: undefined,
        attached: false,
        startLoads: [],
        destroyed: false,
        playingDate: null,
        levelLoaded: (details) => {
          emit('hlsLevelLoaded', { details });
        },
        levelUpdated: (details) => {
          emit('hlsLevelUpdated', { details });
        },
        mediaAttached: () => {
          emit('hlsMediaAttached');
        },
        error: (data) => {
          emit('hlsError', data);
        },
      };
      instances.push(record);
      const hls: LiveHlsLike = {
        loadSource: (url) => {
          record.source = url;
        },
        attachMedia: () => {
          record.attached = true;
          if (!control.attachLater) record.mediaAttached();
        },
        startLoad: (position) => {
          record.startLoads.push(position);
        },
        stopLoad: () => undefined,
        destroy: () => {
          record.destroyed = true;
        },
        get playingDate() {
          return record.playingDate;
        },
        on: (event: string, listener: unknown) => {
          listeners.set(event, [...(listeners.get(event) ?? []), listener as (event: string, data?: unknown) => void]);
        },
      };
      return hls;
    },
  };
  return { module, instances, control };
}

function nth<T>(list: readonly T[], index: number): T {
  const value = list.at(index);
  if (value === undefined) throw new Error(`no element ${String(index)}`);
  return value;
}

// Node's setImmediate (not faked below); the web tsconfig has no Node types.
const immediate = (globalThis as unknown as { setImmediate: (callback: () => void) => void }).setImmediate;

/** Lets pending promises and fetch bodies settle (immediates are not faked). */
async function flush() {
  for (let i = 0; i < 30; i++) {
    await new Promise<void>((resolve) => {
      immediate(resolve);
    });
  }
}

async function advance(ms: number) {
  await vi.advanceTimersByTimeAsync(ms);
  await flush();
}

interface Rig {
  readonly server: ReturnType<typeof fakeServer>;
  readonly video: FakeVideo;
  readonly hls: ReturnType<typeof fakeHlsModule>;
  readonly engine: LiveEngine;
  readonly host: LiveEngineHost;
  readonly container: HTMLElement;
  readonly states: [LiveEngineState, number][];
  readonly programs: LiveProgramState[];
  readonly firstFrames: number[];
  readonly ended: LiveEndReason[];
  readonly errors: string[];
  readonly instance: (index?: number) => FakeHls;
}

/** Every rig of a test, stopped afterwards so no engine keeps window listeners. */
const rigs: Rig[] = [];

function rig(options: { native?: boolean } = {}) {
  const server = fakeServer();
  const video = new FakeVideo();
  video.nativeHls = options.native === true;
  const hls = fakeHlsModule(options.native !== true);
  const container = document.createElement('div');
  document.body.append(container);
  const session = { fetch: server.fetch } as unknown as AuthSession;
  const services: AppServices = { baseUrl: origin, session, api: createApiClient({ baseUrl: origin, fetch: server.fetch }), events: {} as unknown as EventHub };
  const states: [LiveEngineState, number][] = [];
  const programs: LiveProgramState[] = [];
  const firstFrames: number[] = [];
  const ended: LiveEndReason[] = [];
  const errors: string[] = [];
  const host: LiveEngineHost = {
    container,
    channelId: 'c1',
    services,
    playRequest: { uiLanguage: 'en' },
    onProgram: (state) => programs.push(state),
    onState: (state, behind) => states.push([state, behind]),
    onFirstFrame: (at) => firstFrames.push(at.getTime()),
    onEnded: (reason) => ended.push(reason),
    onError: (code) => errors.push(code),
  };
  const factory = liveHlsEngineFactory({ loadHls: () => Promise.resolve(hls.module), createVideo: () => video });
  const engine = factory(livePlay, host);
  const result: Rig = { server, video, hls, engine, host, container, states, programs, firstFrames, ended, errors, instance: (index = -1) => nth(hls.instances, index) };
  rigs.push(result);
  return result;
}

async function start(r: Rig) {
  const started = r.engine.start();
  await flush();
  await started;
}

/** Start, level loaded at +1.5 s and a first frame exactly at the planned time: running at `base + 1500`. */
async function running(options: { native?: boolean } = {}): Promise<Rig> {
  const r = rig(options);
  await start(r);
  await advance(1500);
  if (options.native === true) {
    r.video.startDate = base - 18_000;
    r.video.time = 19.5;
    r.video.fire('playing');
    r.video.fire('seeked');
  } else {
    r.instance().levelLoaded(fragments(base - 18_000, 100));
    r.video.fire('canplay');
    r.instance().playingDate = new Date(base + 1500);
    r.video.time = 119.5;
    r.video.fire('playing');
  }
  await flush();
  return r;
}

const progressBody = (at: number, paused: boolean) => ({ at: iso(at), paused });
const requests = (r: Rig) => r.server.sent.map((s) => `${s.method} ${s.url}`);
const progressSent = (r: Rig) => r.server.sent.filter((s) => s.method === 'POST' && s.url === `${viewer}/progress`);

beforeAll(async () => {
  await initI18n(['en']);
});

beforeEach(() => {
  vi.useFakeTimers({ now: base, toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'Date'] });
});

afterEach(async () => {
  for (const r of rigs.splice(0)) await r.engine.stop();
  vi.useRealTimers();
  document.body.replaceChildren();
});

describe('liveHlsConfig and the playlist helpers', () => {
  it('turns the live timing into hls.js live options with the 4xx retry rule on every load policy', () => {
    const policy = { default: { maxTimeToFirstByteMs: 1, maxLoadTimeMs: 2, timeoutRetry: null, errorRetry: { maxNumRetry: 3, retryDelayMs: 4, maxRetryDelayMs: 5 } } } as LoadPolicy;
    const config = liveHlsConfig({ aheadSeconds: 18 }, { fragLoadPolicy: policy, playlistLoadPolicy: policy, manifestLoadPolicy: policy });
    expect(config.autoStartLoad).toBe(false);
    expect(config.liveSyncDuration).toBe(18);
    expect(config.liveMaxLatencyDuration).toBe(Number.POSITIVE_INFINITY);
    expect(config.startPosition).toBeUndefined();
    for (const loaded of [config.fragLoadPolicy, config.playlistLoadPolicy, config.manifestLoadPolicy]) {
      expect(loaded?.default.errorRetry?.shouldRetry).toBe(retryUnless4xx);
      expect(loaded?.default.errorRetry?.maxNumRetry).toBe(3);
    }
  });

  it('never syncs behind the edge and never lets hls.js jump to the live edge while the playhead is in the window', () => {
    expect(liveHlsConfig({ aheadSeconds: 40 })).toEqual({ autoStartLoad: false, liveSyncDuration: 40, liveMaxLatencyDuration: Number.POSITIVE_INFINITY, startOnSegmentBoundary: true });
    expect(liveHlsConfig({ aheadSeconds: -2 })).toEqual({ autoStartLoad: false, liveSyncDuration: 0, liveMaxLatencyDuration: Number.POSITIVE_INFINITY, startOnSegmentBoundary: true });
  });

  it('reads first program date-time and live edge, also across a discontinuity', () => {
    const text = [
      '#EXTM3U',
      '#EXT-X-MAP:URI="a/init.mp4"',
      `#EXT-X-PROGRAM-DATE-TIME:${iso(base)}`,
      '#EXTINF:6.000,',
      'seg/1.m4s',
      '#EXT-X-DISCONTINUITY',
      '#EXT-X-MAP:URI="b/init.mp4"',
      `#EXT-X-PROGRAM-DATE-TIME:${iso(base + 6000)}`,
      '#EXTINF:2.500,',
      'seg/2.m4s',
    ].join('\n');
    expect(parseLivePlaylist(text)).toEqual({ firstAt: base, edgeAt: base + 8500 });
    expect(parseLivePlaylist('#EXTM3U\n#EXT-X-VERSION:7\n')).toBeNull();
  });

  it('maps a program date-time to the media position and clamps to the loaded fragments', () => {
    const details = fragments(base, 100, 2);
    expect(positionOf(details, base + 7250)).toBe(107.25);
    expect(positionOf(details, base - 5000)).toBe(100);
    expect(positionOf(details, base + 20_000)).toBe(112);
    expect(positionOf({ fragments: [{ start: 0, duration: 6, programDateTime: null }] }, base)).toBeNull();
  });
});

describe('createLiveHlsEngine: start procedure', () => {
  it('pre-fetches the playlist, creates hls.js with the live timing and starts loading at the planned time', async () => {
    const r = rig();
    await start(r);
    expect(requests(r)).toEqual([`GET ${origin}/${liveUrl}`]);
    expect(r.instance().config).toEqual({ autoStartLoad: false, liveSyncDuration: 18, liveMaxLatencyDuration: Number.POSITIVE_INFINITY, startOnSegmentBoundary: true });
    expect(r.instance().source).toBe(`${origin}/${liveUrl}`);
    expect(r.instance().attached).toBe(true);
    expect(r.instance().startLoads).toEqual([]);

    await advance(1500);
    r.instance().levelLoaded(fragments(base - 18_000, 100));
    r.instance().levelLoaded(fragments(base - 12_000, 106));
    expect(r.instance().startLoads).toEqual([119.5]);
    expect(r.video.plays).toBe(0);
    r.video.fire('canplay');
    expect(r.video.plays).toBe(1);
  });

  it('calls play() only after the hls.js start seek has ended, and only once', async () => {
    const r = rig();
    await start(r);
    await advance(1500);
    r.instance().levelLoaded(fragments(base - 18_000, 100));
    r.video.seeking = true;
    r.video.fire('canplay');
    expect(r.video.plays).toBe(0);
    r.video.seeking = false;
    r.video.fire('seeked');
    expect(r.video.plays).toBe(1);
    r.video.fire('canplay');
    r.video.fire('seeked');
    expect(r.video.plays).toBe(1);
  });

  it('a pause before the stream can play keeps it paused', async () => {
    const r = rig();
    await start(r);
    await advance(1500);
    r.instance().levelLoaded(fragments(base - 18_000, 100));
    r.engine.pause();
    r.video.fire('canplay');
    await flush();
    expect(r.video.plays).toBe(0);
    expect(r.states.at(-1)?.[0]).toBe('paused');
  });

  it('counts the local time since the play answer into the server time', async () => {
    const r = rig();
    await advance(2000);
    await start(r);
    expect(r.instance().config).toEqual({ autoStartLoad: false, liveSyncDuration: 16, liveMaxLatencyDuration: Number.POSITIVE_INFINITY, startOnSegmentBoundary: true });
  });

  it('seeks once by planned minus shown above 250 ms, also outside the buffered range, then reports the first frame', async () => {
    const r = rig();
    await start(r);
    await advance(1500);
    r.instance().levelLoaded(fragments(base - 18_000, 100));
    r.video.time = 119.5;
    r.instance().playingDate = new Date(base + 1500 - 3000);
    r.video.fire('playing');
    expect(r.video.seeks).toEqual([122.5]);
    expect(r.firstFrames).toEqual([]);

    r.instance().playingDate = new Date(base + 1500);
    r.video.fire('seeked');
    expect(r.firstFrames).toEqual([base + 1500]);
    expect(r.states.at(-1)).toEqual(['playing', 0]);

    r.instance().playingDate = new Date(base - 5000);
    r.video.fire('waiting');
    r.video.fire('playing');
    r.video.fire('seeked');
    expect(r.video.seeks).toEqual([122.5]);
    expect(r.firstFrames).toEqual([base + 1500]);
    expect(r.states.slice(-2)).toEqual([
      ['buffering', 6500],
      ['playing', 6500],
    ]);
  });

  it('waits for the program date-time after a first playing without one, then corrects once on timeupdate', async () => {
    const r = rig();
    await start(r);
    await advance(1500);
    r.instance().levelLoaded(fragments(base - 18_000, 100));
    r.video.time = 119.5;
    r.video.fire('playing');
    r.video.fire('timeupdate');
    expect(r.video.seeks).toEqual([]);
    expect(r.firstFrames).toEqual([]);
    expect(r.states).toEqual([]);

    r.instance().playingDate = new Date(base + 1500 - 2000);
    r.video.fire('timeupdate');
    r.video.fire('timeupdate');
    expect(r.video.seeks).toEqual([121.5]);
    expect(r.firstFrames).toEqual([]);

    r.instance().playingDate = new Date(base + 1500);
    r.video.fire('seeked');
    r.video.fire('timeupdate');
    expect(r.video.seeks).toEqual([121.5]);
    expect(r.firstFrames).toEqual([base + 1500]);
    expect(r.states).toEqual([['playing', 0]]);
  });

  it('does not seek at exactly 250 ms and seeks backwards when shown is ahead', async () => {
    const r = rig();
    await start(r);
    r.instance().levelLoaded(fragments(base - 18_000, 100));
    r.video.time = 118;
    r.instance().playingDate = new Date(base - 250);
    r.video.fire('playing');
    expect(r.video.seeks).toEqual([]);
    expect(r.firstFrames).toEqual([base]);

    const ahead = rig();
    await start(ahead);
    ahead.instance().levelLoaded(fragments(base - 18_000, 100));
    ahead.video.time = 118;
    ahead.instance().playingDate = new Date(base + 750);
    ahead.video.fire('playing');
    expect(ahead.video.seeks).toEqual([117.25]);
  });

  it('plays native HLS without hls.js and always corrects once by the native program date-time', async () => {
    const r = rig({ native: true });
    await start(r);
    expect(r.hls.instances).toEqual([]);
    expect(r.video.attributes.get('src')).toBe(`${origin}/${liveUrl}`);
    expect(r.video.plays).toBe(1);

    r.video.startDate = base - 18_000;
    r.video.time = 18.125;
    expect(r.engine.shownAt()?.getTime()).toBe(base + 125);
    r.video.fire('playing');
    expect(r.video.seeks).toEqual([18]);
    r.video.fire('seeked');
    expect(r.firstFrames).toEqual([base]);
    expect(r.engine.shownAt()?.getTime()).toBe(base);
  });

  it('rejects start() with LiveEngineUnavailable before any request where neither hls.js nor native HLS plays', async () => {
    const r = rig();
    const unsupported = liveHlsEngineFactory({ loadHls: () => Promise.resolve(fakeHlsModule(false).module), createVideo: () => r.video });
    const engine = unsupported(livePlay, r.host);
    await expect(engine.start()).rejects.toBeInstanceOf(LiveEngineUnavailable);
    expect(r.server.sent).toEqual([]);
    await engine.stop();
  });

  it('takes shownAt from hls.js playingDate', async () => {
    const r = await running();
    r.instance().playingDate = new Date(base + 1234);
    expect(r.engine.shownAt()?.getTime()).toBe(base + 1234);
    r.instance().playingDate = null;
    expect(r.engine.shownAt()).toBeNull();
  });
});

describe('createLiveHlsEngine: program, progress and leaving', () => {
  it('asks now at the shown time on the first frame and again when the shown time passes the program end', async () => {
    const r = rig();
    r.server.on(
      'GET',
      '/api/v1/channels/c1/now',
      json({ serverTime: iso(base), program: program1, offsetMs: 0, next: program2 }),
      json({ serverTime: iso(base), program: program2, offsetMs: 0, next: null }),
    );
    await start(r);
    await advance(1500);
    r.instance().levelLoaded(fragments(base - 18_000, 100));
    r.instance().playingDate = new Date(base + 1500);
    r.video.fire('playing');
    await flush();
    expect(r.programs).toEqual([{ program: program1, next: program2 }]);

    r.instance().playingDate = new Date(base + 4999);
    await advance(1000);
    expect(r.programs).toHaveLength(1);

    r.instance().playingDate = new Date(base + 5000);
    await advance(1000);
    expect(r.programs).toEqual([
      { program: program1, next: program2 },
      { program: program2, next: null },
    ]);
    expect(requests(r).filter((q) => q.includes('/now'))).toEqual([
      `GET ${origin}/api/v1/channels/c1/now?at=${encodeURIComponent(iso(base + 1500))}`,
      `GET ${origin}/api/v1/channels/c1/now?at=${encodeURIComponent(iso(base + 5000))}`,
    ]);
  });

  it('reports progress every 10 s with the shown time', async () => {
    const r = await running();
    await advance(8000);
    expect(progressSent(r)).toEqual([]);
    await advance(500);
    r.instance().playingDate = new Date(base + 12_000);
    await advance(10_000);
    expect(progressSent(r).map((s) => [s.body, s.keepalive])).toEqual([
      [progressBody(base + 1500, false), false],
      [progressBody(base + 12_000, false), false],
    ]);
  });

  it('sends the last progress and the leave with keepalive on pagehide, and stop() does not leave again', async () => {
    const r = await running();
    window.dispatchEvent(new Event('pagehide'));
    await flush();
    expect(r.server.sent.map((s) => [s.method, s.url, s.body, s.keepalive])).toEqual([
      ['GET', `${origin}/${liveUrl}`, undefined, false],
      ['GET', `${origin}/api/v1/channels/c1/now?at=${encodeURIComponent(iso(base + 1500))}`, undefined, false],
      ['POST', `${viewer}/progress`, progressBody(base + 1500, false), true],
      ['DELETE', viewer, undefined, true],
    ]);
    await r.engine.stop();
    expect(r.server.sent).toHaveLength(4);
    expect(r.video.removed).toBe(true);
  });

  it('ends revoked when the page comes back from the back-forward cache', async () => {
    const r = await running();
    const notPersisted = new Event('pageshow');
    Object.defineProperty(notPersisted, 'persisted', { value: false });
    window.dispatchEvent(notPersisted);
    expect(r.ended).toEqual([]);
    const persisted = new Event('pageshow');
    Object.defineProperty(persisted, 'persisted', { value: true });
    window.dispatchEvent(persisted);
    expect(r.ended).toEqual(['revoked']);
    expect(r.instance().destroyed).toBe(true);
  });

  it('stop() reports, leaves, destroys hls.js and removes the video; no request afterwards', async () => {
    const r = await running();
    const before = r.server.sent.length;
    await r.engine.stop();
    await flush();
    expect(r.server.sent.slice(before).map((s) => [s.method, s.url, s.body])).toEqual([
      ['POST', `${viewer}/progress`, progressBody(base + 1500, false)],
      ['DELETE', viewer, undefined],
    ]);
    expect(r.instance().destroyed).toBe(true);
    expect(r.video.removed).toBe(true);
    await advance(30_000);
    expect(r.server.sent).toHaveLength(before + 2);
  });

  it('sends every request through host.services with the channel id in its path', async () => {
    const r = await running();
    r.engine.pause();
    await advance(10_000);
    r.server.on('GET', `/${liveUrl}`, m3u8(playlist(base + 30_000)));
    r.server.on('POST', '/api/v1/live/c1/viewers/v1/timeshift', json({ url: shiftUrl, rev: 'abc', startsAt: iso(base + 1500) }));
    r.server.on('GET', `/${shiftUrl}`, m3u8(playlist(base + 1500, 3)));
    r.server.on('DELETE', '/api/v1/live/c1/viewers/v1/timeshift', noContent);
    await r.engine.resume();
    await r.engine.goLive();
    await r.engine.stop();
    const paths = new Set(r.server.sent.map((s) => `${s.method} ${new URL(s.url).pathname}`));
    expect(paths).toEqual(
      new Set([
        'GET /api/v1/channels/c1/now',
        'POST /api/v1/live/c1/viewers/v1/progress',
        `GET /${liveUrl}`,
        'POST /api/v1/live/c1/viewers/v1/timeshift',
        `GET /${shiftUrl}`,
        'DELETE /api/v1/live/c1/viewers/v1/timeshift',
        'DELETE /api/v1/live/c1/viewers/v1',
      ]),
    );
    expect(r.server.sent.every((s) => s.url.startsWith(`${origin}/api/v1/`))).toBe(true);
  });
});

describe('createLiveHlsEngine: pause, timeshift and back to live', () => {
  it('pauses with a progress report and resumes within the window from the paused position', async () => {
    const r = await running();
    r.engine.pause();
    await flush();
    expect(r.video.pauses).toBe(1);
    expect(r.states.at(-1)).toEqual(['paused', 0]);
    await advance(20_000);
    await r.engine.resume();
    await flush();
    expect(r.video.plays).toBe(2);
    expect(r.states.at(-1)).toEqual(['playing', 20_000]);
    expect(progressSent(r).map((s) => s.body)).toEqual([
      progressBody(base + 1500, true),
      progressBody(base + 1500, true),
      progressBody(base + 1500, true),
      progressBody(base + 1500, false),
    ]);
    expect(requests(r).some((q) => q.includes('/timeshift'))).toBe(false);
    expect(r.hls.instances).toHaveLength(1);
  });

  it('starts a timeshift stream beyond the window and plays it in state timeshift', async () => {
    const r = await running();
    r.engine.pause();
    await advance(60_000);
    r.server.on('GET', `/${liveUrl}`, m3u8(playlist(base + 30_000)));
    r.server.on('POST', '/api/v1/live/c1/viewers/v1/timeshift', json({ url: shiftUrl, rev: 'abc', startsAt: iso(base + 1500) }));
    r.server.on('GET', `/${shiftUrl}`, m3u8(playlist(base + 1500, 3)));
    const resumed = r.engine.resume();
    await flush();
    await resumed;

    const shift = r.server.sent.find((s) => s.url === `${viewer}/timeshift`);
    expect(shift?.body).toEqual({ at: iso(base + 1500) });
    expect(r.instance(0).destroyed).toBe(true);
    expect(r.instance().source).toBe(`${origin}/${shiftUrl}`);
    expect(r.instance().config).toEqual({ autoStartLoad: false, liveSyncDuration: 18, liveMaxLatencyDuration: Number.POSITIVE_INFINITY, startOnSegmentBoundary: true });
    expect(r.container.querySelector('[role="status"]')).toBeNull();

    const plays = r.video.plays;
    r.instance().levelLoaded(fragments(base + 1500, 0, 3));
    expect(r.instance().startLoads).toEqual([0]);
    expect(r.video.plays).toBe(plays);
    r.video.fire('canplay');
    expect(r.video.plays).toBe(plays + 1);
    r.instance().playingDate = new Date(base + 1500);
    r.video.time = 0;
    r.video.fire('playing');
    expect(r.engine.canGoLive).toBe(true);
    expect(r.states.at(-1)).toEqual(['timeshift', 60_000]);
    expect(progressSent(r).at(-1)?.body).toEqual(progressBody(base + 1500, false));
  });

  for (const [status, code] of [
    [429, 'playback.limit_reached'],
    [404, 'request.not_found'],
  ] as const) {
    it(`shows "timeshift not possible" and resumes live on a timeshift ${String(status)}`, async () => {
      const r = await running();
      r.engine.pause();
      await advance(60_000);
      r.server.on('GET', `/${liveUrl}`, m3u8(playlist(base + 30_000)));
      r.server.on('POST', '/api/v1/live/c1/viewers/v1/timeshift', problem(status, code));
      const resumed = r.engine.resume();
      await flush();
      await resumed;

      const notice = r.container.querySelector('[role="status"]');
      expect(notice?.textContent).toBe('Watching from the pause is not possible right now. Back to live.');
      expect(notice?.className).toBe('livetv-live-notice');
      expect(r.hls.instances.map((h) => h.source)).toEqual([`${origin}/${liveUrl}`, `${origin}/${liveUrl}`]);
      expect(r.instance().config).toEqual({ autoStartLoad: false, liveSyncDuration: 4.5, liveMaxLatencyDuration: Number.POSITIVE_INFINITY, startOnSegmentBoundary: true });

      r.instance().levelLoaded(fragments(base + 30_000, 200));
      r.instance().playingDate = new Date(base + 61_500);
      r.video.fire('playing');
      expect(r.states.at(-1)).toEqual(['playing', 0]);
      await advance(noticeMs);
      expect(r.container.querySelector('[role="status"]')).toBeNull();
    });
  }

  it('shows "timeshift starting" while the timeshift request runs', async () => {
    const r = await running();
    r.engine.pause();
    await advance(60_000);
    r.server.on('GET', `/${liveUrl}`, m3u8(playlist(base + 30_000)));
    const gate: { open: () => void } = { open: () => undefined };
    r.server.on(
      'POST',
      '/api/v1/live/c1/viewers/v1/timeshift',
      () =>
        new Promise<Response>((resolve) => {
          gate.open = () => {
            resolve(json({ url: shiftUrl, rev: 'abc', startsAt: iso(base + 1500) })());
          };
        }),
    );
    r.server.on('GET', `/${shiftUrl}`, m3u8(playlist(base + 1500, 3)));
    const resumed = r.engine.resume();
    await flush();
    expect(r.container.querySelector('[role="status"]')?.textContent).toBe('Starting timeshift …');
    gate.open();
    await flush();
    await resumed;
    expect(r.container.querySelector('[role="status"]')).toBeNull();
    expect(r.instance().source).toBe(`${origin}/${shiftUrl}`);
  });

  it('goLive() ends the timeshift stream and restarts live; a 429 keeps the timeshift with a notice', async () => {
    const r = await running();
    r.engine.pause();
    await advance(60_000);
    r.server.on('GET', `/${liveUrl}`, m3u8(playlist(base + 30_000)), m3u8(playlist(base + 61_500 - 18_000)));
    r.server.on('POST', '/api/v1/live/c1/viewers/v1/timeshift', json({ url: shiftUrl, rev: 'abc', startsAt: iso(base + 1500) }));
    r.server.on('GET', `/${shiftUrl}`, m3u8(playlist(base + 1500, 3)));
    r.server.on('DELETE', '/api/v1/live/c1/viewers/v1/timeshift', problem(429, 'livetv.capacity'), noContent);
    await r.engine.resume();
    r.instance().levelLoaded(fragments(base + 1500, 0, 3));
    r.instance().playingDate = new Date(base + 1500);
    r.video.fire('playing');

    await r.engine.goLive();
    expect(r.container.querySelector('[role="status"]')?.textContent).toBe('Back to live is not possible right now. Try again in a moment.');
    expect(r.hls.instances).toHaveLength(2);
    expect(r.states.at(-1)?.[0]).toBe('timeshift');

    const before = r.server.sent.length;
    await r.engine.goLive();
    expect(r.server.sent.slice(before, before + 2).map((s) => `${s.method} ${s.url}`)).toEqual([`DELETE ${viewer}/timeshift`, `GET ${origin}/${liveUrl}`]);
    expect(r.container.querySelector('[role="status"]')).toBeNull();
    expect(r.instance(1).destroyed).toBe(true);
    expect(r.instance().source).toBe(`${origin}/${liveUrl}`);
    expect(r.instance().config).toEqual({ autoStartLoad: false, liveSyncDuration: 18, liveMaxLatencyDuration: Number.POSITIVE_INFINITY, startOnSegmentBoundary: true });
    r.instance().levelLoaded(fragments(base + 61_500 - 18_000, 300));
    expect(r.instance().startLoads).toEqual([318]);
    r.instance().playingDate = new Date(base + 61_500);
    r.video.time = 318;
    r.video.fire('playing');
    expect(r.states.at(-1)).toEqual(['playing', 0]);
    expect(progressSent(r).at(-1)?.body).toEqual(progressBody(base + 1500, false));
  });

  it('goLive() is a no-op while playing live', async () => {
    const r = await running();
    const before = r.server.sent.length;
    await r.engine.goLive();
    expect(r.server.sent).toHaveLength(before);
  });

  const timeshiftRoute = '/api/v1/live/c1/viewers/v1/timeshift';
  const shiftView = { url: shiftUrl, rev: 'abc', startsAt: iso(base + 1500) };
  const withoutProgress = (r: Rig, from: number) =>
    r.server.sent
      .slice(from)
      .filter((s) => !s.url.endsWith('/progress'))
      .map((s) => `${s.method} ${s.url}`);

  /** Paused 60 s, then resume answers beyond the window; the live playlist of the back-to-live start ends 18 s ahead. */
  async function pausedBeyondWindow() {
    const r = await running();
    r.engine.pause();
    await advance(60_000);
    r.server.on('GET', `/${liveUrl}`, m3u8(playlist(base + 30_000)), m3u8(playlist(base + 61_500 - 18_000)));
    r.server.on('DELETE', timeshiftRoute, noContent);
    return r;
  }

  /** The fresh live start after back to live: `startLoad` at the planned time, first frame, state `playing`. */
  function expectLiveResumed(r: Rig) {
    expect(r.instance().source).toBe(`${origin}/${liveUrl}`);
    expect(r.instance().destroyed).toBe(false);
    r.instance().levelLoaded(fragments(base + 61_500 - 18_000, 300));
    expect(r.instance().startLoads).toEqual([318]);
    r.instance().playingDate = new Date(base + 61_500);
    r.video.time = 318;
    r.video.fire('playing');
    expect(r.states.at(-1)).toEqual(['playing', 0]);
    expect(r.ended).toEqual([]);
    expect(r.errors).toEqual([]);
  }

  it('goLive() during a pending timeshift start waits for its answer, then stops the timeshift and restarts live', async () => {
    const r = await pausedBeyondWindow();
    const gate: { open: () => void } = { open: () => undefined };
    r.server.on(
      'POST',
      timeshiftRoute,
      () =>
        new Promise<Response>((resolve) => {
          gate.open = () => {
            resolve(json(shiftView)());
          };
        }),
    );
    r.server.on('GET', `/${shiftUrl}`, m3u8(playlist(base + 1500, 3)));
    const from = r.server.sent.length;
    const resumed = r.engine.resume();
    await flush();
    const wentLive = r.engine.goLive();
    await flush();
    expect(withoutProgress(r, from)).toEqual([`GET ${origin}/${liveUrl}`, `POST ${viewer}/timeshift`]);

    gate.open();
    await flush();
    await resumed;
    await wentLive;
    expect(withoutProgress(r, from)).toEqual([
      `GET ${origin}/${liveUrl}`,
      `POST ${viewer}/timeshift`,
      `GET ${origin}/${shiftUrl}`,
      `DELETE ${viewer}/timeshift`,
      `GET ${origin}/${liveUrl}`,
    ]);
    expect(r.hls.instances.map((h) => [h.source, h.destroyed])).toEqual([
      [`${origin}/${liveUrl}`, true],
      [`${origin}/${shiftUrl}`, true],
      [`${origin}/${liveUrl}`, false],
    ]);
    expectLiveResumed(r);
  });

  it('goLive() during a pending timeshift playlist load waits for that load, then restarts live', async () => {
    const r = await pausedBeyondWindow();
    r.server.on('POST', timeshiftRoute, json(shiftView));
    const gate: { open: () => void } = { open: () => undefined };
    r.server.on(
      'GET',
      `/${shiftUrl}`,
      () =>
        new Promise<Response>((resolve) => {
          gate.open = () => {
            resolve(m3u8(playlist(base + 1500, 3))());
          };
        }),
    );
    const from = r.server.sent.length;
    const resumed = r.engine.resume();
    await flush();
    const wentLive = r.engine.goLive();
    await flush();
    expect(withoutProgress(r, from)).toEqual([`GET ${origin}/${liveUrl}`, `POST ${viewer}/timeshift`, `GET ${origin}/${shiftUrl}`]);
    expect(r.hls.instances).toHaveLength(1);

    gate.open();
    await flush();
    await resumed;
    await wentLive;
    expect(withoutProgress(r, from)).toEqual([
      `GET ${origin}/${liveUrl}`,
      `POST ${viewer}/timeshift`,
      `GET ${origin}/${shiftUrl}`,
      `DELETE ${viewer}/timeshift`,
      `GET ${origin}/${liveUrl}`,
    ]);
    expect(r.hls.instances.map((h) => [h.source, h.destroyed])).toEqual([
      [`${origin}/${liveUrl}`, true],
      [`${origin}/${shiftUrl}`, true],
      [`${origin}/${liveUrl}`, false],
    ]);
    expectLiveResumed(r);
  });

  it('back to live from a running timeshift: late events of the shift instance do nothing', async () => {
    const r = await pausedBeyondWindow();
    r.server.on('POST', timeshiftRoute, json(shiftView));
    r.server.on('GET', `/${shiftUrl}`, m3u8(playlist(base + 1500, 3)));
    await r.engine.resume();
    const shift = r.instance();
    await r.engine.goLive();
    expect(shift.destroyed).toBe(true);
    const sent = r.server.sent.length;
    shift.levelLoaded(fragments(base + 1500, 0, 3));
    shift.error({ details: 'levelLoadError', fatal: true, response: { code: 404 } });
    await flush();
    expect(shift.startLoads).toEqual([]);
    expect(r.server.sent).toHaveLength(sent);
    expectLiveResumed(r);
  });

  /** `DELETE .../timeshift` answers only once `open()` runs. */
  function gatedDelete(r: Rig, answer: () => Response) {
    const gate: { open: () => void } = { open: () => undefined };
    r.server.on(
      'DELETE',
      timeshiftRoute,
      () =>
        new Promise<Response>((resolve) => {
          gate.open = () => {
            resolve(answer());
          };
        }),
    );
    return gate;
  }

  it('back to live: a fatal 404 of the shift playlist while the DELETE is pending still restarts live', async () => {
    const r = await pausedBeyondWindow();
    r.server.on('POST', timeshiftRoute, json(shiftView));
    r.server.on('GET', `/${shiftUrl}`, m3u8(playlist(base + 1500, 3)));
    const gate = gatedDelete(r, noContent);
    await r.engine.resume();
    const shift = r.instance();
    const from = r.server.sent.length;
    const wentLive = r.engine.goLive();
    await flush();
    shift.error({ details: 'levelLoadError', fatal: true, response: { code: 404 } });
    await flush();
    gate.open();
    await wentLive;
    expect(withoutProgress(r, from)).toEqual([`DELETE ${viewer}/timeshift`, `GET ${origin}/${liveUrl}`]);
    expect(shift.destroyed).toBe(true);
    expectLiveResumed(r);
  });

  it('back to live refused with 429 after a fatal error of the shift stream: the stream failure counts', async () => {
    const r = await pausedBeyondWindow();
    r.server.on('POST', timeshiftRoute, json(shiftView));
    r.server.on('GET', `/${shiftUrl}`, m3u8(playlist(base + 1500, 3)));
    r.server.on('GET', '/api/v1/channels/c1', problem(404, 'channel.not_found'));
    const gate = gatedDelete(r, problem(429, 'livetv.capacity'));
    await r.engine.resume();
    const wentLive = r.engine.goLive();
    await flush();
    r.instance().error({ details: 'levelLoadError', fatal: true, response: { code: 404 } });
    await flush();
    gate.open();
    await wentLive;
    await flush();
    expect(r.ended).toEqual(['gone']);
  });

  it('a refused play of the timeshift stream reports paused with the cause, and the next resume plays it', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    const r = await pausedBeyondWindow();
    r.server.on('POST', timeshiftRoute, json(shiftView));
    r.server.on('GET', `/${shiftUrl}`, m3u8(playlist(base + 1500, 3)), m3u8(playlist(base + 1500, 4)));
    await r.engine.resume();
    r.video.refusePlay = 'NotAllowedError';
    r.instance().levelLoaded(fragments(base + 1500, 0, 3));
    r.video.fire('canplay');
    await flush();
    expect(r.states.at(-1)?.[0]).toBe('paused');
    expect(warn).toHaveBeenCalledWith('live HLS: play() refused', 'NotAllowedError');

    r.video.refusePlay = null;
    const plays = r.video.plays;
    await r.engine.resume();
    expect(r.video.plays).toBe(plays + 1);
    expect(r.server.sent.filter((s) => s.method === 'POST' && s.url === `${viewer}/timeshift`)).toHaveLength(1);
    expect(r.hls.instances).toHaveLength(2);
    expect(r.states.at(-1)?.[0]).toBe('timeshift');
    warn.mockRestore();
  });

  it('a refused play at tune-in reports paused, and resume plays the live stream without a timeshift', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    const r = rig();
    r.video.refusePlay = 'AbortError';
    await start(r);
    await advance(1500);
    r.instance().levelLoaded(fragments(base - 18_000, 100));
    r.video.fire('canplay');
    await flush();
    expect(r.states).toEqual([['paused', 0]]);
    expect(warn).toHaveBeenCalledWith('live HLS: play() refused', 'AbortError');

    r.video.refusePlay = null;
    await r.engine.resume();
    expect(r.states.at(-1)?.[0]).toBe('playing');
    expect(r.hls.instances).toHaveLength(1);
    warn.mockRestore();
  });

  it('starts loading only after the media source of the reused element is open (WebKit)', async () => {
    const r = await pausedBeyondWindow();
    r.server.on('POST', timeshiftRoute, json(shiftView));
    r.server.on('GET', `/${shiftUrl}`, m3u8(playlist(base + 1500, 3)));
    await r.engine.resume();
    r.hls.control.attachLater = true;
    await r.engine.goLive();
    const plays = r.video.plays;
    r.instance().levelLoaded(fragments(base + 61_500 - 18_000, 300));
    expect(r.instance().startLoads).toEqual([]);
    expect(r.video.plays).toBe(plays);
    r.instance().mediaAttached();
    expect(r.instance().startLoads).toEqual([318]);
    r.video.fire('canplay');
    expect(r.video.plays).toBe(plays + 1);
  });
});

describe('createLiveHlsEngine: error mapping', () => {
  const fatal = (code: number): HlsErrorData => ({ details: 'levelLoadError', fatal: true, response: { code } });

  it('ends gone when the channel answers 404 after a fatal playlist 404', async () => {
    const r = await running();
    r.server.on('GET', '/api/v1/channels/c1', problem(404, 'channel.not_found'));
    const before = r.server.sent.length;
    r.instance().error(fatal(404));
    await flush();
    expect(r.ended).toEqual(['gone']);
    expect(requests(r).slice(before)).toEqual([`GET ${origin}/api/v1/channels/c1`]);
    expect(r.instance().destroyed).toBe(true);
  });

  for (const [reason, expected] of [
    ['revoked', 'revoked'],
    ['timeout', 'revoked'],
    ['replaced', 'replaced'],
    ['stopped', 'stopped'],
    ['advanced', 'stopped'],
  ] as const) {
    it(`maps a fatal 401 with the session ended ${reason} to ${expected}`, async () => {
      const r = await running();
      r.server.on('POST', '/api/v1/live/c1/viewers/v1/progress', json(endedSession(reason)));
      const before = r.server.sent.length;
      r.instance().error(fatal(401));
      await flush();
      expect(r.ended).toEqual([expected]);
      expect(r.server.sent.slice(before).map((s) => [s.method, s.url, s.body])).toEqual([
        ['GET', `${origin}/api/v1/channels/c1`, undefined],
        ['POST', `${viewer}/progress`, progressBody(base + 1500, false)],
      ]);
    });
  }

  it('maps a fatal 404 with the channel present and a progress 404 to revoked', async () => {
    const r = await running();
    r.server.on('POST', '/api/v1/live/c1/viewers/v1/progress', problem(404, 'playback.session_not_found'));
    r.instance().error(fatal(404));
    await flush();
    expect(r.ended).toEqual(['revoked']);
  });

  it('fails with server.unavailable when the session is still active after a fatal 401', async () => {
    const r = await running();
    r.instance().error(fatal(401));
    await flush();
    expect(r.ended).toEqual([]);
    expect(r.errors).toEqual(['server.unavailable']);
  });

  it('maps a fatal 429 to limit and a fatal 503 to server.unavailable without asking the server', async () => {
    const limited = await running();
    const before = limited.server.sent.length;
    limited.instance().error({ details: 'fragLoadError', fatal: true, response: { code: 429 } });
    await flush();
    expect(limited.ended).toEqual(['limit']);
    expect(limited.server.sent).toHaveLength(before);

    const failed = await running();
    const sentBefore = failed.server.sent.length;
    failed.instance().error(fatal(503));
    await flush();
    expect(failed.errors).toEqual(['server.unavailable']);
    expect(failed.ended).toEqual([]);
    expect(failed.server.sent).toHaveLength(sentBefore);
  });

  it('ignores a non-fatal error', async () => {
    const r = await running();
    const before = r.server.sent.length;
    r.instance().error({ details: 'fragLoadError', fatal: false, response: { code: 404 } });
    await flush();
    expect(r.server.sent).toHaveLength(before);
    expect(r.ended).toEqual([]);
  });

  it('maps a playlist pre-fetch 429 to limit and 503 to server.unavailable', async () => {
    const limited = rig();
    limited.server.on('GET', `/${liveUrl}`, problem(429, 'livetv.capacity'));
    await start(limited);
    expect(limited.ended).toEqual(['limit']);
    expect(limited.hls.instances).toEqual([]);

    const failed = rig();
    failed.server.on('GET', `/${liveUrl}`, problem(503, 'server.unavailable'));
    await start(failed);
    expect(failed.errors).toEqual(['server.unavailable']);
  });

  it('asks the server after a native media error and after a native stall of 10 s', async () => {
    const errored = await running({ native: true });
    errored.server.on('POST', '/api/v1/live/c1/viewers/v1/progress', json(endedSession('replaced')));
    errored.video.fire('error');
    await flush();
    expect(errored.ended).toEqual(['replaced']);

    const stalled = await running({ native: true });
    stalled.server.on('GET', '/api/v1/channels/c1', problem(404, 'channel.not_found'));
    await advance(9000);
    expect(stalled.ended).toEqual([]);
    await advance(2000);
    expect(stalled.ended).toEqual(['gone']);
  });
});

describe('createLiveHlsEngine: seek range', () => {
  const content = (id: number, from: number, to: number): ProgramView => ({ id, itemId: `i${String(id)}`, title: `P${String(id)}`, role: 'content', startsAt: iso(from), endsAt: iso(to), inPointMs: 0, outPointMs: to - from });
  const filler = (id: number, from: number, to: number): ProgramView => ({ ...content(id, from, to), role: 'preRoll', title: '' });
  const nowAnswer = (program: ProgramView, next: ProgramView | null) => json({ serverTime: iso(base), program, offsetMs: 0, next });
  const range = (r: Rig) => {
    const value = r.engine.seekRange();
    return value === null ? null : [value.start.getTime(), value.end.getTime()];
  };

  it('ends at the planned live position on the server clock, not at the playlist edge 18 s ahead', async () => {
    const r = rig();
    expect(r.engine.canSeek).toBe(true);
    expect(r.engine.seekRange()).toBeNull();
    await start(r);
    await advance(1500);
    r.instance().levelLoaded(fragments(base - 18_000, 100));
    r.instance().playingDate = new Date(base + 1500);
    r.video.fire('playing');
    await flush();
    expect(range(r)).toEqual([base - 60_000, base + 1500]);
    await advance(3000);
    expect(range(r)).toEqual([base - 60_000, base + 4500]);
  });

  it('starts at the current program after tune-in during content and during a filler', async () => {
    const during = rig();
    const program = content(7, base - 30_000, base + 40_000);
    during.server.on('GET', '/api/v1/channels/c1/now', nowAnswer(program, null));
    await start(during);
    during.instance().levelLoaded(fragments(base - 18_000, 100));
    during.instance().playingDate = new Date(base);
    during.video.fire('playing');
    await flush();
    expect(range(during)).toEqual([base - 30_000, base]);

    const inFiller = rig();
    const preRoll = filler(8, base - 10_000, base + 3000);
    inFiller.server.on('GET', '/api/v1/channels/c1/now', nowAnswer(preRoll, content(9, base + 3000, base + 90_000)));
    await start(inFiller);
    inFiller.instance().levelLoaded(fragments(base - 18_000, 100));
    inFiller.instance().playingDate = new Date(base);
    inFiller.video.fire('playing');
    await flush();
    expect(range(inFiller)).toEqual([base - 10_000, base]);
  });

  it('keeps the start of content program P once a loaded fragment passed its end, also in the filler after it', async () => {
    const r = rig();
    const p = content(1, base - 60_000, base + 20_000);
    const f = filler(2, base + 20_000, base + 80_000);
    r.server.on('GET', '/api/v1/channels/c1/now', nowAnswer(p, f), nowAnswer(f, null));
    await start(r);
    r.instance().levelLoaded(fragments(base - 18_000, 100));
    r.instance().playingDate = new Date(base);
    r.video.fire('playing');
    await flush();
    r.instance().levelUpdated(fragments(base - 12_000, 106));
    expect(range(r)).toEqual([base - 60_000, base]);

    await advance(21_000);
    r.instance().playingDate = new Date(base + 20_500);
    await advance(1000);
    expect(r.programs.map((s) => s.program.id)).toEqual([1, 2]);
    expect(range(r)).toEqual([base - 60_000, base + 22_000]);
  });

  it('never counts a filler as left: in the content after it the range starts at that content', async () => {
    const r = rig();
    const f = filler(3, base - 20_000, base + 2000);
    const c = content(4, base + 2000, base + 90_000);
    r.server.on('GET', '/api/v1/channels/c1/now', nowAnswer(f, c), nowAnswer(c, null));
    await start(r);
    r.instance().levelLoaded(fragments(base - 18_000, 100));
    r.instance().playingDate = new Date(base);
    r.video.fire('playing');
    await flush();
    r.instance().playingDate = new Date(base + 2500);
    await advance(3000);
    expect(r.programs.map((s) => s.program.id)).toEqual([3, 4]);
    expect(range(r)).toEqual([base + 2000, base + 3000]);
  });

  it('a seek from P2 back into P1 reports P1 within one tick and leaves the range start unchanged', async () => {
    const r = rig();
    r.server.on('GET', '/api/v1/channels/c1/now', nowAnswer(program1, program2), nowAnswer(program2, null), nowAnswer(program1, program2));
    await start(r);
    await advance(1500);
    r.instance().levelLoaded(fragments(base - 18_000, 100));
    r.instance().playingDate = new Date(base + 1500);
    r.video.fire('playing');
    await flush();
    await advance(5000);
    r.instance().playingDate = new Date(base + 6000);
    await advance(1000);
    expect(r.programs.map((s) => s.program.id)).toEqual([1, 2]);
    expect(range(r)?.[0]).toBe(base - 60_000);

    await r.engine.seekTo(new Date(base + 2000));
    expect(r.video.seeks.at(-1)).toBe(120);
    r.instance().playingDate = new Date(base + 2000);
    await advance(1000);
    expect(r.programs.map((s) => s.program.id)).toEqual([1, 2, 1]);
    expect(range(r)?.[0]).toBe(base - 60_000);
  });

  it('is null for native HLS without getStartDate', async () => {
    const r = rig({ native: true });
    Reflect.deleteProperty(r.video, 'getStartDate');
    await start(r);
    r.video.fire('playing');
    await flush();
    expect(r.engine.seekRange()).toBeNull();
    await r.engine.seekTo(new Date(base - 5000));
    expect(r.video.seeks).toEqual([]);
  });

  it('follows the native seekable range for the advance', async () => {
    const r = rig({ native: true });
    const p = content(5, base - 60_000, base + 10_000);
    const f = filler(6, base + 10_000, base + 70_000);
    r.server.on('GET', '/api/v1/channels/c1/now', nowAnswer(p, f), nowAnswer(f, null));
    await start(r);
    r.video.startDate = base - 18_000;
    r.video.time = 18;
    r.video.fire('playing');
    r.video.fire('seeked');
    await flush();
    r.video.seekableRange = [0, 36];
    await advance(5000);
    r.video.time = 24;
    await advance(5000);
    r.video.time = 29;
    await advance(2000);
    expect(r.programs.map((s) => s.program.id)).toEqual([5, 6]);
    expect(range(r)?.[0]).toBe(base - 60_000);
  });
});

describe('createLiveHlsEngine: seekTo', () => {
  const timeshiftRoute = '/api/v1/live/c1/viewers/v1/timeshift';
  const shiftPosts = (r: Rig) => r.server.sent.filter((s) => s.method === 'POST' && s.url === `${viewer}/timeshift`).map((s) => s.body);
  const shiftAt = (startsAt: number, url = shiftUrl) => json({ url, rev: 'abc', startsAt: iso(startsAt) });
  const after = (r: Rig, from: number) =>
    r.server.sent
      .slice(from)
      .filter((s) => !s.url.endsWith('/progress') && !s.url.includes('/now'))
      .map((s) => `${s.method} ${s.url}`);
  const notice = (r: Rig) => r.container.querySelector('[role="status"]')?.textContent ?? null;

  /** The shift stream started at `startsAt` plays its first frame on time. */
  function shiftPlays(r: Rig, startsAt: number) {
    r.instance().levelLoaded(fragments(startsAt, 0, 3));
    r.video.fire('canplay');
    r.instance().playingDate = new Date(startsAt);
    r.video.time = 0;
    r.video.fire('playing');
  }

  /** Running live, then a seek before the window into a shift stream that starts at `startsAt` and plays. */
  async function shifted(startsAt: number) {
    const r = await running();
    r.server.on('POST', timeshiftRoute, shiftAt(startsAt));
    r.server.on('GET', `/${shiftUrl}`, m3u8(playlist(startsAt, 3)));
    r.server.on('DELETE', timeshiftRoute, noContent);
    await r.engine.seekTo(new Date(startsAt));
    shiftPlays(r, startsAt);
    await flush();
    return r;
  }

  it('seeks in place inside the window by the latest level details, reports timeshift, and goes live in place', async () => {
    const r = await running();
    r.instance().levelUpdated(fragments(base - 6000, 112));
    const from = r.server.sent.length;
    await r.engine.seekTo(new Date(base - 3000));
    expect(after(r, from)).toEqual([`GET ${origin}/${liveUrl}`]);
    expect(r.video.seeks).toEqual([115]);
    expect(r.hls.instances).toHaveLength(1);
    expect(r.states.at(-1)?.[0]).toBe('timeshift');
    expect(r.engine.canGoLive).toBe(true);

    await r.engine.goLive();
    expect(after(r, from)).toEqual([`GET ${origin}/${liveUrl}`]);
    expect(r.video.seeks).toEqual([115, 119.5]);
    expect(r.states.at(-1)?.[0]).toBe('playing');
    expect(r.hls.instances).toHaveLength(1);
  });

  it('seeks native HLS in place through getStartDate()', async () => {
    const r = await running({ native: true });
    await r.engine.seekTo(new Date(base - 3000));
    expect(r.video.seeks.at(-1)).toBe(15);
    expect(r.states.at(-1)?.[0]).toBe('timeshift');
  });

  it('a stall leaving the picture 400 ms behind keeps playing, also over the ticks', async () => {
    const r = await running();
    r.instance().playingDate = new Date(base + 1100);
    r.video.fire('waiting');
    r.video.fire('playing');
    expect(r.states.slice(-2)).toEqual([
      ['buffering', 400],
      ['playing', 400],
    ]);
    await advance(3000);
    expect(r.states.at(-1)?.[0]).toBe('playing');
  });

  it('reports the distance behind live again on the tick once it changed by more than a second', async () => {
    const r = await running();
    const count = r.states.length;
    await advance(500);
    expect(r.states).toHaveLength(count);
    await advance(1000);
    expect(r.states.slice(count)).toEqual([['playing', 1500]]);
  });

  it('a seek before the window starts a timeshift at the target clamped into the range', async () => {
    const r = await running();
    r.server.on('POST', timeshiftRoute, shiftAt(base - 60_000));
    r.server.on('GET', `/${shiftUrl}`, m3u8(playlist(base - 60_000, 3)));
    await r.engine.seekTo(new Date(base - 100_000));
    expect(shiftPosts(r)).toEqual([{ at: iso(base - 60_000) }]);
    expect(r.instance().source).toBe(`${origin}/${shiftUrl}`);
    shiftPlays(r, base - 60_000);
    expect(r.states.at(-1)).toEqual(['timeshift', 61_500]);
  });

  it('a seek from a shift stream before its window starts a second timeshift', async () => {
    const r = await shifted(base - 60_000);
    r.server.on('GET', `/${shiftUrl}`, m3u8(playlist(base - 40_000, 3)));
    r.server.on('POST', timeshiftRoute, shiftAt(base - 50_000, 'api/v1/live/c1/tok/shift/def/live.m3u8'));
    r.server.on('GET', '/api/v1/live/c1/tok/shift/def/live.m3u8', m3u8(playlist(base - 50_000, 3)));
    await r.engine.seekTo(new Date(base - 50_000));
    expect(shiftPosts(r)).toEqual([{ at: iso(base - 60_000) }, { at: iso(base - 50_000) }]);
    expect(r.instance().source).toBe(`${origin}/api/v1/live/c1/tok/shift/def/live.m3u8`);
  });

  it('a seek past the shift edge into the live window stops the timeshift and loads live once at the target', async () => {
    const r = await shifted(base - 60_000);
    const from = r.server.sent.length;
    const seeks = r.video.seeks.length;
    await r.engine.seekTo(new Date(base - 5000));
    expect(after(r, from)).toEqual([`GET ${origin}/${shiftUrl}`, `GET ${origin}/${liveUrl}`, `DELETE ${viewer}/timeshift`, `GET ${origin}/${liveUrl}`]);
    expect(r.instance().source).toBe(`${origin}/${liveUrl}`);
    r.instance().levelLoaded(fragments(base - 18_000, 100));
    expect(r.instance().startLoads).toEqual([113]);
    r.video.fire('canplay');
    r.instance().playingDate = new Date(base - 5000);
    r.video.time = 113;
    r.video.fire('playing');
    expect(r.video.seeks).toHaveLength(seeks);
    expect(r.states.at(-1)).toEqual(['timeshift', 6500]);
    expect(r.instance().startLoads).toEqual([113]);
  });

  it('a seek to the live position while shifted goes back to live', async () => {
    const r = await shifted(base - 60_000);
    r.server.on('DELETE', timeshiftRoute, noContent);
    const from = r.server.sent.length;
    await r.engine.seekTo(new Date(base + 1500 - 200));
    expect(after(r, from)).toEqual([`DELETE ${viewer}/timeshift`, `GET ${origin}/${liveUrl}`]);
    r.instance().levelLoaded(fragments(base - 18_000, 100));
    expect(r.instance().startLoads).toEqual([119.5]);
  });

  it('a seek refused with 404 request.not_found keeps the shift stream and its position and shows the notice', async () => {
    const r = await shifted(base - 60_000);
    r.server.on('GET', `/${shiftUrl}`, m3u8(playlist(base - 40_000, 3)));
    r.server.on('POST', timeshiftRoute, problem(404, 'request.not_found'));
    const seeks = r.video.seeks.length;
    await r.engine.seekTo(new Date(base - 50_000));
    expect(notice(r)).toBe('This point cannot be played right now.');
    expect(r.hls.instances).toHaveLength(2);
    expect(r.instance().destroyed).toBe(false);
    expect(r.video.seeks).toHaveLength(seeks);
    expect(r.states.at(-1)?.[0]).toBe('timeshift');
    await advance(noticeMs);
    expect(notice(r)).toBeNull();
  });

  it('a seek refused with 404 while live keeps the live stream with the notice', async () => {
    const r = await running();
    r.server.on('POST', timeshiftRoute, problem(404, 'request.not_found'));
    await r.engine.seekTo(new Date(base - 40_000));
    expect(notice(r)).toBe('This point cannot be played right now.');
    expect(r.hls.instances).toHaveLength(1);
    expect(r.instance().destroyed).toBe(false);
  });

  it('another refusal while shifted reloads the live stream with the notice', async () => {
    const r = await shifted(base - 60_000);
    r.server.on('GET', `/${shiftUrl}`, m3u8(playlist(base - 40_000, 3)));
    r.server.on('POST', timeshiftRoute, problem(429, 'playback.limit_reached'));
    await r.engine.seekTo(new Date(base - 50_000));
    expect(notice(r)).toBe('Watching from the pause is not possible right now. Back to live.');
    expect(r.hls.instances.map((h) => [h.source, h.destroyed])).toEqual([
      [`${origin}/${liveUrl}`, true],
      [`${origin}/${shiftUrl}`, true],
      [`${origin}/${liveUrl}`, false],
    ]);
  });

  it('two seeks during one pending timeshift start give exactly two starts: the first and the last target', async () => {
    const r = await running();
    const gate: { open: () => void } = { open: () => undefined };
    r.server.on(
      'POST',
      timeshiftRoute,
      () =>
        new Promise<Response>((resolve) => {
          gate.open = () => {
            resolve(shiftAt(base - 30_000)());
          };
        }),
      shiftAt(base - 55_000, 'api/v1/live/c1/tok/shift/def/live.m3u8'),
    );
    r.server.on('GET', `/${shiftUrl}`, m3u8(playlist(base - 30_000, 3)));
    r.server.on('GET', '/api/v1/live/c1/tok/shift/def/live.m3u8', m3u8(playlist(base - 55_000, 3)));
    const first = r.engine.seekTo(new Date(base - 30_000));
    await flush();
    void r.engine.seekTo(new Date(base - 50_000));
    const last = r.engine.seekTo(new Date(base - 55_000));
    await flush();
    expect(shiftPosts(r)).toEqual([{ at: iso(base - 30_000) }]);
    gate.open();
    await flush();
    shiftPlays(r, base - 30_000);
    await first;
    await last;
    expect(shiftPosts(r)).toEqual([{ at: iso(base - 30_000) }, { at: iso(base - 55_000) }]);
  });

  it('a seek during the start waits for the first frame', async () => {
    const r = rig();
    await start(r);
    await advance(1500);
    r.instance().levelLoaded(fragments(base - 18_000, 100));
    const seeked = r.engine.seekTo(new Date(base - 3000));
    await flush();
    expect(r.video.seeks).toEqual([]);
    expect(requests(r)).toEqual([`GET ${origin}/${liveUrl}`]);
    r.video.fire('canplay');
    r.instance().playingDate = new Date(base + 1500);
    r.video.fire('playing');
    await seeked;
    expect(r.video.seeks).toEqual([115]);
    expect(r.firstFrames).toEqual([base + 1500]);
  });

  it('a seek while paused stays paused and resume plays at the target', async () => {
    const r = await running();
    r.engine.pause();
    const plays = r.video.plays;
    await r.engine.seekTo(new Date(base - 3000));
    expect(r.video.seeks).toEqual([115]);
    expect(r.video.paused).toBe(true);
    expect(r.video.plays).toBe(plays);
    expect(r.states.at(-1)?.[0]).toBe('paused');
    await r.engine.resume();
    expect(r.video.plays).toBe(plays + 1);
    expect(r.states.at(-1)?.[0]).toBe('timeshift');
    expect(shiftPosts(r)).toEqual([]);
  });

  it('a seek while paused before the loaded window starts its timeshift on resume, and plays only after canplay', async () => {
    const r = await running();
    r.engine.pause();
    r.server.on('POST', timeshiftRoute, shiftAt(base - 50_000));
    r.server.on('GET', `/${shiftUrl}`, m3u8(playlist(base - 50_000, 3)));
    await r.engine.seekTo(new Date(base - 50_000));
    expect(shiftPosts(r)).toEqual([]);
    const plays = r.video.plays;
    await r.engine.resume();
    expect(shiftPosts(r)).toEqual([{ at: iso(base - 50_000) }]);
    r.instance().levelLoaded(fragments(base - 50_000, 0, 3));
    expect(r.video.plays).toBe(plays);
    r.video.fire('canplay');
    expect(r.video.plays).toBe(plays + 1);
  });

  it('resume after an in-place seek while paused waits for seeked before play()', async () => {
    const r = await running();
    r.engine.pause();
    r.server.on('POST', timeshiftRoute, shiftAt(base - 50_000));
    r.server.on('GET', `/${shiftUrl}`, m3u8(playlist(base - 50_000, 3)));
    await r.engine.seekTo(new Date(base - 50_000));
    r.server.on('GET', `/${liveUrl}`, m3u8(playlist(base - 60_000, 12)));
    r.video.seeking = true;
    const plays = r.video.plays;
    await r.engine.resume();
    expect(shiftPosts(r)).toEqual([]);
    expect(r.video.plays).toBe(plays);
    r.video.seeking = false;
    r.video.fire('seeked');
    expect(r.video.plays).toBe(plays + 1);
  });
});

describe('createLiveHlsEngine: volume and picture in picture', () => {
  it('setVolume sets the volume and mutes at 0', async () => {
    const r = await running();
    r.engine.setVolume(0.4);
    expect([r.video.volume, r.video.muted]).toEqual([0.4, false]);
    r.engine.setVolume(0);
    expect([r.video.volume, r.video.muted]).toEqual([0, true]);
    r.engine.setVolume(0.7);
    expect([r.video.volume, r.video.muted]).toEqual([0.7, false]);
  });

  it('offers its video element for picture in picture', () => {
    const r = rig();
    const element = document.createElement('video');
    const engine = liveHlsEngineFactory({ loadHls: () => Promise.resolve(r.hls.module), createVideo: () => element })(livePlay, r.host);
    expect(engine.pictureInPictureElement()).toBe(element);
    expect(r.engine.pictureInPictureElement()).toBeNull();
  });
});

describe('livetv-live texts', () => {
  it('has the engine notices in German and English', () => {
    const de = i18n.getFixedT('de');
    const en = i18n.getFixedT('en');
    expect(en('livetvPlayer.live.timeshiftUnavailable')).toBe('Watching from the pause is not possible right now. Back to live.');
    expect(de('livetvPlayer.live.timeshiftUnavailable')).toBe('Zeitversetztes Ansehen ist gerade nicht möglich. Weiter mit Live.');
    expect(en('livetvPlayer.live.backToLiveUnavailable')).toBe('Back to live is not possible right now. Try again in a moment.');
    expect(de('livetvPlayer.live.backToLiveUnavailable')).toBe('Zurück zu Live ist gerade nicht möglich. Versuch es gleich noch einmal.');
    expect(de('livetvPlayer.live.timeshiftStarting')).toBe('Zeitversetztes Ansehen startet …');
    expect(en('livetvPlayer.live.seekUnavailable')).toBe('This point cannot be played right now.');
    expect(de('livetvPlayer.live.seekUnavailable')).toBe('Diese Stelle lässt sich gerade nicht abspielen.');
  });
});
