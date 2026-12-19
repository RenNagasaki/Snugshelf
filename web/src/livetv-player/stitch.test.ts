import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import type { components } from '../api/schema.gen';
import type { AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import type { ServerEvent } from '../events/sse';
import type { MediaEngine, MediaEngineOptions, MediaSourceSpec } from '../player/mediaEngine';
import { startProgressReporter } from '../player/progress';
import type { ChannelPlayResponse, LiveEngine, LiveEngineHost, ProgramView } from './engine';
import {
  correctionLatencyCapMs,
  createStitchEngineWith,
  outPointTimerMs,
  preloadRetryMs,
  slateRecheckMs,
  stitchMutedEvent,
  stitchOverlayOf,
  stitchViewOf,
  type StitchDeps,
} from './stitch';

type DecideResponse = components['schemas']['DecideResponse'];
type NowView = components['schemas']['NowView'];

const origin = 'http://localhost:3000';
const epoch = Date.parse('2026-12-02T20:00:00Z');
/** The local clock runs one hour behind the server; every planned position goes through the server offset. */
const skewMs = 3_600_000;
const iso = (ms: number) => new Date(ms).toISOString();
const sec = 1000;

function program(id: number, startMs: number, lengthMs: number, overrides: Partial<ProgramView> = {}): ProgramView {
  return {
    id,
    itemId: `item-${String(id)}`,
    title: `Program ${String(id)}`,
    role: 'content',
    startsAt: iso(epoch + startMs),
    endsAt: iso(epoch + startMs + lengthMs),
    inPointMs: 0,
    outPointMs: lengthMs,
    ...overrides,
  };
}

/** Four 30 s movies from the epoch. */
const movies = (): ProgramView[] => [program(1, 0, 30 * sec), program(2, 30 * sec, 30 * sec), program(3, 60 * sec, 30 * sec), program(4, 90 * sec, 30 * sec)];

function decision(sessionId: string, mode: DecideResponse['mode'] = 'directPlay', subtitles: DecideResponse['subtitles'] = []): DecideResponse {
  return {
    sessionId,
    mode,
    reasons: [],
    streamUrl: `/api/v1/media/${sessionId}/stream`,
    subtitles,
    startPositionTicks: 0,
    audioTracks: [],
    subtitleTracks: [],
    audioStreamId: null,
    subtitleStreamId: null,
    subtitleBurned: false,
  };
}

const json = (status: number, body: unknown) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const problem = (status: number, code: string) => json(status, { status, code, title: code });

interface Recorded {
  readonly method: string;
  readonly path: string;
  readonly at: string | null;
  body: Record<string, unknown> | null;
}

interface FakeVideo {
  readonly el: HTMLVideoElement;
  readonly seeks: number[];
  playCalls: number;
  autoRoll: boolean;
  /** Seek-to-frame time of every seek, null = the test completes seeks itself. */
  seekLatencyMs: number | null;
  rejectPlay: string | null;
  endAt: number | null;
  readyState: number;
  /** The next load starts like hls.js on a real element: not playable yet and inside its start seek. */
  holdStart: boolean;
  roll(): void;
  completeSeek(): void;
  end(): void;
}

function fakeVideo(): FakeVideo {
  const el = document.createElement('video');
  let base = 0;
  let baseAt = Date.now();
  let rolling = false;
  let paused = true;
  let seeking = false;
  const time = () => {
    const value = rolling && !paused && !seeking ? base + (Date.now() - baseAt) / 1000 : base;
    return fake.endAt === null ? value : Math.min(value, fake.endAt);
  };
  const freeze = () => {
    base = time();
    baseAt = Date.now();
  };
  const fake: FakeVideo = {
    el,
    seeks: [],
    playCalls: 0,
    autoRoll: true,
    seekLatencyMs: null,
    rejectPlay: null,
    endAt: null,
    readyState: 4,
    holdStart: false,
    roll: () => {
      freeze();
      rolling = true;
      el.dispatchEvent(new Event('playing'));
    },
    completeSeek: () => {
      seeking = false;
      baseAt = Date.now();
      el.dispatchEvent(new Event('seeked'));
    },
    end: () => {
      freeze();
      rolling = false;
      el.dispatchEvent(new Event('ended'));
    },
  };
  Object.defineProperty(el, 'currentTime', {
    configurable: true,
    get: time,
    set: (value: number) => {
      fake.seeks.push(value);
      base = value;
      baseAt = Date.now();
      seeking = true;
      if (fake.seekLatencyMs !== null) window.setTimeout(() => {
          fake.completeSeek();
        }, fake.seekLatencyMs);
    },
  });
  Object.defineProperty(el, 'paused', { configurable: true, get: () => paused });
  Object.defineProperty(el, 'seeking', { configurable: true, get: () => seeking });
  Object.defineProperty(el, 'readyState', { configurable: true, get: () => fake.readyState });
  el.play = () => {
    fake.playCalls += 1;
    if (fake.rejectPlay !== null) {
      const name = fake.rejectPlay;
      fake.rejectPlay = null;
      if (name === 'AbortError') fake.readyState = 0;
      return Promise.reject(new DOMException('refused', name));
    }
    freeze();
    paused = false;
    if (fake.autoRoll) fake.roll();
    return Promise.resolve();
  };
  el.pause = () => {
    freeze();
    paused = true;
  };
  (fake as unknown as { setBase: (value: number) => void }).setBase = (value) => {
    base = value;
    baseAt = Date.now();
    rolling = false;
    if (fake.holdStart) {
      fake.holdStart = false;
      fake.readyState = 1;
      seeking = true;
    }
  };
  return fake;
}

interface FakeMedia {
  readonly video: HTMLVideoElement;
  readonly loads: { source: MediaSourceSpec; startSeconds: number; autoplay: boolean | undefined }[];
  destroyed: boolean;
  readonly options: MediaEngineOptions;
}

interface Server {
  now: (at: number) => NowView | Response;
  decide: (body: Record<string, unknown>) => Response | Promise<Response>;
  progress: (sessionId: string) => Response | Promise<Response>;
  info: () => Response;
}

interface SetupOptions {
  readonly schedule?: ProgramView[];
  readonly at?: number;
  readonly lead?: number;
  readonly playDecision?: DecideResponse | null;
  readonly autoRoll?: boolean;
}

function setup(options: SetupOptions = {}) {
  const schedule = options.schedule ?? movies();
  const tuneAt = epoch + (options.at ?? 7 * sec);
  vi.setSystemTime(tuneAt - skewMs);
  const serverNow = () => Date.now() + skewMs;
  const programAt = (at: number): NowView | Response => {
    const index = schedule.findIndex((p) => Date.parse(p.startsAt) <= at && at < Date.parse(p.endsAt));
    const found = schedule[index];
    if (found === undefined) return problem(503, 'channel.schedule_pending');
    return { serverTime: iso(serverNow()), program: found, offsetMs: at - Date.parse(found.startsAt), next: schedule[index + 1] ?? null };
  };
  let sessions = 1;
  const server: Server = {
    now: programAt,
    decide: () => {
      sessions += 1;
      return json(200, decision(`s${String(sessions)}`));
    },
    progress: (sessionId) => json(200, { id: sessionId, itemId: 'x', mode: 'directPlay', state: 'active' }),
    info: () => json(200, { stallSeconds: 4 }),
  };
  const requests: Recorded[] = [];
  const fetch = async (request: Request): Promise<Response> => {
    const url = new URL(request.url);
    const entry: Recorded = { method: request.method, path: url.pathname, at: url.searchParams.get('at'), body: null };
    requests.push(entry);
    const text = await request.clone().text();
    entry.body = text === '' ? null : (JSON.parse(text) as Record<string, unknown>);
    if (entry.path === '/api/v1/system/info') return server.info();
    if (entry.path === '/api/v1/channels/c1/now') {
      const answer = server.now(entry.at === null ? serverNow() : Date.parse(entry.at));
      return answer instanceof Response ? answer : json(200, answer);
    }
    if (entry.path === '/api/v1/playback/decide') return server.decide(entry.body ?? {});
    const progress = /^\/api\/v1\/sessions\/([^/]+)\/progress$/.exec(entry.path);
    if (progress?.[1] !== undefined) return server.progress(progress[1]);
    if (request.method === 'DELETE') return new Response(null, { status: 204 });
    return problem(404, 'request.not_found');
  };
  const listeners = new Set<(event: ServerEvent) => void>();
  const events = {
    subscribe: (listener: (event: ServerEvent) => void) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
  } as unknown as EventHub;
  const services: AppServices = {
    baseUrl: origin,
    session: { fetch } as unknown as AuthSession,
    api: createApiClient({ baseUrl: origin, fetch }),
    events,
  };
  const videos: FakeVideo[] = [];
  const medias: FakeMedia[] = [];
  const byElement = new Map<HTMLVideoElement, FakeVideo>();
  const deps: StitchDeps = {
    now: () => Date.now(),
    timers: {
      setInterval: (handler, ms) => window.setInterval(handler, ms),
      clearInterval: (id) => {
        window.clearInterval(id);
      },
      setTimeout: (handler, ms) => window.setTimeout(handler, ms),
      clearTimeout: (id) => {
        window.clearTimeout(id);
      },
      now: () => Date.now(),
    },
    createVideo: () => {
      const video = fakeVideo();
      video.autoRoll = options.autoRoll ?? true;
      videos.push(video);
      byElement.set(video.el, video);
      return video.el;
    },
    createMediaEngine: (engineOptions) => {
      const media: FakeMedia = { video: engineOptions.video as HTMLVideoElement, loads: [], destroyed: false, options: engineOptions };
      medias.push(media);
      const engine: MediaEngine = {
        load: (source, startSeconds, autoplay) => {
          media.loads.push({ source, startSeconds, autoplay });
          (byElement.get(media.video) as unknown as { setBase: (value: number) => void }).setBase(startSeconds);
          return Promise.resolve();
        },
        source: () => media.loads.at(-1)?.source,
        destroy: () => {
          media.destroyed = true;
        },
      };
      return engine;
    },
    startReporter: startProgressReporter,
  };
  const log: string[] = [];
  const container = document.createElement('div');
  document.body.append(container);
  const playRequest = { deviceProfile: { containers: ['mp4'] } as never, uiLanguage: 'de' };
  const host: LiveEngineHost = {
    container,
    channelId: 'c1',
    services,
    playRequest,
    onProgram: (state) => log.push(`program ${String(state.program.id)}`),
    onState: (state, behind) => log.push(`state ${state} ${String(Math.round(behind / 100) * 100)}`),
    onFirstFrame: () => log.push('firstFrame'),
    onEnded: (reason) => log.push(`ended ${reason}`),
    onError: (code) => log.push(`error ${code}`),
  };
  const initial = programAt(tuneAt) as NowView;
  const play: ChannelPlayResponse = {
    mode: 'clientStitching',
    stitch: {
      now: initial,
      decision: options.playDecision === undefined ? decision('s1') : options.playDecision,
      preloadLeadSeconds: options.lead ?? 10,
    },
  };
  const engine: LiveEngine = createStitchEngineWith(deps)(play, host);
  const visible = () => videos.find((v) => !v.el.classList.contains('stitch-video-standby')) as FakeVideo;
  const standby = () => videos.find((v) => v.el.classList.contains('stitch-video-standby')) as FakeVideo;
  return {
    engine,
    server,
    requests,
    videos,
    medias,
    log,
    container,
    serverNow,
    visible,
    standby,
    /** Advances the fake clock until the server time is `ms` after the epoch. */
    advanceTo: (ms: number) => vi.advanceTimersByTimeAsync(epoch + ms - serverNow()),
    emit: (sessionId: string, endReason: string) => {
      for (const listener of [...listeners]) {
        listener({ id: undefined, type: 'session', data: JSON.stringify({ sessionId, userId: 'u', itemId: 'i', state: 'ended', endReason }) });
      }
    },
    emitChannel: (channelId: string, change: string) => {
      for (const listener of [...listeners]) listener({ id: undefined, type: 'channel', data: JSON.stringify({ channelId, change }) });
    },
    decides: () => requests.filter((r) => r.path === '/api/v1/playback/decide'),
    retuneNows: () => requests.filter((r) => r.path === '/api/v1/channels/c1/now' && r.at === null),
    progressOf: (sessionId: string) => requests.filter((r) => r.path === `/api/v1/sessions/${sessionId}/progress`),
    mediaOf: (video: FakeVideo) => medias.filter((m) => m.video === video.el).at(-1),
  };
}

type Harness = ReturnType<typeof setup>;

function firstVideo(h: Harness): FakeVideo {
  const video = h.videos[0];
  if (video === undefined) throw new Error('no video');
  return video;
}

async function started(options: SetupOptions = {}): Promise<Harness> {
  const harness = setup(options);
  await harness.engine.start();
  await vi.advanceTimersByTimeAsync(0);
  return harness;
}

function deferred() {
  let resolve: (response: Response) => void = () => undefined;
  const promise = new Promise<Response>((r) => {
    resolve = r;
  });
  return { promise, resolve };
}

const shownOffset = (h: Harness) => (h.engine.shownAt()?.getTime() ?? Number.NaN) - h.serverNow();

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
  document.body.replaceChildren();
});

describe('tune-in and correction', () => {
  it('loads the planned position corrected by the time since the server time, paused, then plays', async () => {
    const h = setup();
    await vi.advanceTimersByTimeAsync(400);
    await h.engine.start();
    const media = h.mediaOf(h.visible());
    expect(media?.loads).toEqual([{ source: { url: `${origin}/api/v1/media/s1/stream`, mode: 'directPlay' }, startSeconds: 7.4, autoplay: false }]);
    expect(h.visible().playCalls).toBe(1);
    expect(h.log).toEqual(['program 1', 'firstFrame', 'state playing 0']);
    expect(h.container.querySelector('.stitch')?.children).toHaveLength(4);
  });

  it('seeks when the shown position is more than 500 ms off, not at 500 ms or less', async () => {
    const off = await started({ autoRoll: false });
    await vi.advanceTimersByTimeAsync(600);
    off.visible().roll();
    await vi.advanceTimersByTimeAsync(outPointTimerMs);
    expect(off.visible().seeks).toHaveLength(1);

    const near = await started({ autoRoll: false });
    await vi.advanceTimersByTimeAsync(450);
    near.visible().roll();
    await vi.advanceTimersByTimeAsync(5 * sec);
    expect(near.visible().seeks).toEqual([]);
  });

  it('direct play with 1500 ms first-load latency and 100 ms seek latency ends within 500 ms of planned', async () => {
    const h = await started({ autoRoll: false });
    h.visible().seekLatencyMs = 100;
    await vi.advanceTimersByTimeAsync(1500);
    h.visible().roll();
    await vi.advanceTimersByTimeAsync(1000);
    expect(h.visible().seeks).toHaveLength(1);
    expect(Math.abs(shownOffset(h))).toBeLessThanOrEqual(500);
    await vi.advanceTimersByTimeAsync(4000);
    expect(h.visible().seeks).toHaveLength(1);
  });

  it('remux: the first correction adds the load latency, the second the measured seek latency', async () => {
    const h = await started({ autoRoll: false, playDecision: decision('s1', 'remux') });
    h.visible().seekLatencyMs = 300;
    await vi.advanceTimersByTimeAsync(1500);
    h.visible().roll();
    const plannedFirst = (h.serverNow() + outPointTimerMs - epoch) / 1000;
    await vi.advanceTimersByTimeAsync(outPointTimerMs);
    expect(Math.abs((h.visible().seeks[0] ?? 0) - (plannedFirst + 1.5))).toBeLessThanOrEqual(0.06);
    await vi.advanceTimersByTimeAsync(300);
    const plannedSecond = (h.serverNow() + outPointTimerMs - epoch) / 1000;
    await vi.advanceTimersByTimeAsync(outPointTimerMs);
    expect(h.visible().seeks).toHaveLength(2);
    expect(Math.abs((h.visible().seeks[1] ?? 0) - (plannedSecond + 0.3))).toBeLessThanOrEqual(0.06);
    await vi.advanceTimersByTimeAsync(2000);
    expect(h.visible().seeks).toHaveLength(2);
    expect(Math.abs(shownOffset(h))).toBeLessThanOrEqual(500);
  });

  it('caps the latency added to a correction at 2 s', async () => {
    const h = await started({ autoRoll: false, playDecision: decision('s1', 'transcode') });
    await vi.advanceTimersByTimeAsync(3000);
    h.visible().roll();
    const planned = (h.serverNow() + outPointTimerMs - epoch) / 1000;
    await vi.advanceTimersByTimeAsync(outPointTimerMs);
    expect(h.visible().seeks[0]).toBeCloseTo(planned + correctionLatencyCapMs / 1000, 1);
  });

  it('runs at most two corrections and none after the 5 s window', async () => {
    const h = await started({ autoRoll: false });
    await vi.advanceTimersByTimeAsync(1000);
    h.visible().roll();
    await vi.advanceTimersByTimeAsync(outPointTimerMs);
    h.visible().completeSeek();
    (h.visible() as unknown as { setBase: (v: number) => void }).setBase(5);
    h.visible().roll();
    await vi.advanceTimersByTimeAsync(outPointTimerMs);
    h.visible().completeSeek();
    (h.visible() as unknown as { setBase: (v: number) => void }).setBase(5);
    h.visible().roll();
    await vi.advanceTimersByTimeAsync(6000);
    expect(h.visible().seeks).toHaveLength(2);
  });

  it('never corrects with 2 s or less of the program left', async () => {
    const h = await started({ autoRoll: false, at: 27_500 });
    await vi.advanceTimersByTimeAsync(600);
    h.visible().roll();
    await vi.advanceTimersByTimeAsync(1000);
    expect(h.visible().seeks).toEqual([]);
  });

  it('keeps shownAt while the element is seeking', async () => {
    const h = await started({ autoRoll: false });
    await vi.advanceTimersByTimeAsync(1000);
    h.visible().roll();
    await vi.advanceTimersByTimeAsync(outPointTimerMs);
    expect(h.visible().seeks).toHaveLength(1);
    const before = h.engine.shownAt()?.getTime();
    await vi.advanceTimersByTimeAsync(700);
    expect(h.engine.shownAt()?.getTime()).toBe(before);
    h.visible().completeSeek();
    await vi.advanceTimersByTimeAsync(200);
    expect(h.engine.shownAt()?.getTime()).toBeGreaterThan(before ?? 0);
  });

  it('adds the text subtitle tracks of the decision, never as default', async () => {
    const subtitles = [{ streamId: 'sub1', language: 'en', url: '/api/v1/media/s1/sub1.vtt', forced: false, assUrl: '', infoUrl: '' }];
    const h = await started({ playDecision: decision('s1', 'directPlay', subtitles) });
    const tracks = [...h.visible().el.querySelectorAll('track')];
    expect(tracks.map((t) => [t.kind, t.src, t.srclang, t.default, t.dataset.streamId])).toEqual([
      ['subtitles', `${origin}/api/v1/media/s1/sub1.vtt`, 'en', false, 'sub1'],
    ]);
    expect(stitchViewOf(h.engine)?.current()).toEqual({ video: h.visible().el, decision: decision('s1', 'directPlay', subtitles) });
  });
});

describe('preload', () => {
  it('sends decide with channelId, preloadFor and the next in-point at the out-point minus the lead', async () => {
    const h = await started();
    await h.advanceTo(19_900);
    expect(h.decides()).toEqual([]);
    await h.advanceTo(20_100);
    const nows = h.requests.filter((r) => r.path === '/api/v1/channels/c1/now');
    expect(nows.map((r) => r.at)).toEqual([iso(epoch + 30 * sec)]);
    expect(h.decides().map((r) => r.body)).toEqual([
      { itemId: 'item-2', deviceProfile: { containers: ['mp4'] }, channelId: 'c1', positionTicks: 0, subtitleOff: false, uiLanguage: 'de', preloadFor: 's1' },
    ]);
    expect(h.mediaOf(h.standby())?.loads).toEqual([{ source: { url: `${origin}/api/v1/media/s2/stream`, mode: 'directPlay' }, startSeconds: 0, autoplay: false }]);
  });

  it('takes the lead from preloadLeadSeconds', async () => {
    const h = await started({ lead: 7 });
    await h.advanceTo(22_900);
    expect(h.decides()).toEqual([]);
    await h.advanceTo(23_100);
    expect(h.decides().map((r) => r.body?.preloadFor)).toEqual(['s1']);
  });

  it('preloads the movie after a 3 s clip only once the clip session is promoted', async () => {
    const clip = program(2, 30 * sec, 3 * sec, { role: 'postRoll', title: 'Clip' });
    const h = await started({ schedule: [program(1, 0, 30 * sec), clip, program(3, 33 * sec, 30 * sec)] });
    const clipProgress = deferred();
    h.server.progress = (id) => (id === 's2' ? clipProgress.promise : json(200, { id, itemId: 'x', mode: 'directPlay', state: 'active' }));
    await h.advanceTo(31_000);
    expect(h.log).toContain('program 2');
    expect(h.progressOf('s2')).toHaveLength(1);
    expect(h.decides()).toHaveLength(1);
    clipProgress.resolve(json(200, { id: 's2', itemId: 'clip', mode: 'directPlay', state: 'active' }));
    await vi.advanceTimersByTimeAsync(outPointTimerMs * 2);
    expect(h.decides().map((r) => [r.body?.itemId, r.body?.preloadFor])).toEqual([
      ['item-2', 's1'],
      ['item-3', 's2'],
    ]);
  });

  it('retries a refused preload decide once after 1 s and does not re-tune before the out-point', async () => {
    const h = await started();
    let calls = 0;
    h.server.decide = () => {
      calls += 1;
      return calls === 1 ? problem(409, 'playback.preload_invalid') : json(200, decision('s2'));
    };
    await h.advanceTo(20_100);
    expect(h.decides()).toHaveLength(1);
    await vi.advanceTimersByTimeAsync(preloadRetryMs);
    expect(h.decides().map((r) => r.body?.preloadFor)).toEqual(['s1', 's1']);
    await h.advanceTo(30_100);
    expect(h.retuneNows()).toEqual([]);
    expect(h.log).toContain('program 2');
  });

  it('sends no progress of the preload before the swap', async () => {
    const h = await started();
    await h.advanceTo(29_900);
    expect(h.decides()).toHaveLength(1);
    expect(h.progressOf('s2')).toEqual([]);
    expect(h.progressOf('s1').length).toBeGreaterThan(0);
  });
});

describe('out-point', () => {
  it('plays the standby element before any request resolves, then old progress before new progress', async () => {
    const h = await started();
    await h.advanceTo(28_000);
    const pending = deferred();
    h.server.progress = () => pending.promise;
    const incoming = h.standby();
    const before = h.requests.length;
    await h.advanceTo(30_060);
    expect(incoming.playCalls).toBe(1);
    expect(h.visible()).toBe(incoming);
    const after = h.requests.slice(before);
    expect(after.map((r) => r.path)).toEqual(['/api/v1/sessions/s1/progress']);
    expect(after[0]?.body?.positionTicks).toBe(300_000_000);
    pending.resolve(json(200, { id: 's1', itemId: 'x', mode: 'directPlay', state: 'active' }));
    await vi.advanceTimersByTimeAsync(0);
    expect(h.requests.slice(before).map((r) => `${r.method} ${r.path}`)).toEqual([
      'POST /api/v1/sessions/s1/progress',
      'POST /api/v1/sessions/s2/progress',
    ]);
    expect(h.requests.some((r) => r.method === 'DELETE')).toBe(false);
    expect(h.log.filter((l) => l.startsWith('program'))).toEqual(['program 1', 'program 2']);
  });

  it('holds the frame when the element ends before the out-point and swaps at the out-point', async () => {
    const h = await started();
    h.visible().endAt = 29.6;
    await h.advanceTo(29_650);
    h.visible().end();
    const outgoing = h.visible();
    await h.advanceTo(29_900);
    expect(h.visible()).toBe(outgoing);
    await h.advanceTo(30_100);
    expect(h.visible()).not.toBe(outgoing);
    expect(h.retuneNows()).toEqual([]);
  });

  it('re-tunes when no preload is there at the out-point', async () => {
    const h = await started();
    h.server.decide = (body) => (body.preloadFor === undefined ? json(200, decision('s9')) : problem(409, 'playback.preload_invalid'));
    await h.advanceTo(30_100);
    expect(h.decides().map((r) => r.body?.preloadFor ?? null)).toEqual(['s1', 's1', null]);
    expect(h.retuneNows()).toHaveLength(1);
    expect(h.decides().at(-1)?.body?.itemId).toBe('item-2');
  });
});

describe('unplayable items and slates', () => {
  it('shows the slate until endsAt for a play answer without decision, then tunes in', async () => {
    const h = await started({ playDecision: null });
    const slate = h.container.querySelector<HTMLElement>('.stitch-slate');
    expect(slate?.hidden).toBe(false);
    expect(h.medias).toEqual([]);
    expect(shownOffset(h)).toBe(0);
    expect(h.log).toEqual(['program 1', 'firstFrame', 'state playing 0']);
    await h.advanceTo(29_900);
    expect(h.decides()).toEqual([]);
    await h.advanceTo(30_100);
    expect(h.retuneNows()).toHaveLength(1);
    expect(h.decides().map((r) => [r.body?.itemId, r.body?.preloadFor])).toEqual([['item-2', undefined]]);
    expect(slate?.hidden).toBe(true);
  });

  it.each([
    [404, 'item.not_found'],
    [409, 'playback.not_playable'],
  ])('a preload refused with %i %s gives the slate at the out-point and preloads the program after it for the anchor', async (status, code) => {
    const h = await started();
    h.server.decide = (body) => (body.itemId === 'item-2' ? problem(status, code) : json(200, decision('s3')));
    await h.advanceTo(30_100);
    expect(h.container.querySelector<HTMLElement>('.stitch-slate')?.hidden).toBe(false);
    expect(h.progressOf('s1').at(-1)?.body?.positionTicks).toBe(300_000_000);
    await h.advanceTo(50_100);
    expect(h.decides().map((r) => [r.body?.itemId, r.body?.preloadFor])).toEqual([
      ['item-2', 's1'],
      ['item-3', 's1'],
    ]);
    await h.advanceTo(60_100);
    expect(h.retuneNows()).toEqual([]);
    expect(h.log.filter((l) => l.startsWith('program'))).toEqual(['program 1', 'program 2', 'program 3']);
    expect(h.progressOf('s3')).toHaveLength(1);
  });

  it.each([
    [404, 'item.not_found'],
    [409, 'playback.parts_unavailable'],
  ])('a re-tune refused with %i %s shows the slate and never re-tunes that program again', async (status, code) => {
    const h = await started();
    h.server.decide = () => problem(status, code);
    h.mediaOf(h.visible())?.options.onFailure({ cause: 'http', status: 404 });
    await vi.advanceTimersByTimeAsync(0);
    expect(h.container.querySelector<HTMLElement>('.stitch-slate')?.hidden).toBe(false);
    await h.advanceTo(29_900);
    expect(h.decides().filter((r) => r.body?.itemId === 'item-1')).toHaveLength(1);
    expect(h.retuneNows()).toHaveLength(1);
    expect(h.log.some((l) => l.startsWith('ended') || l.startsWith('error'))).toBe(false);
  });

  it('content, slate, content: one preload decide for the anchor at slate end minus the lead, swap at endsAt', async () => {
    const h = await started({ schedule: [program(1, 0, 30 * sec), program(2, 30 * sec, 30 * sec, { itemId: null, role: 'fallback' }), program(3, 60 * sec, 30 * sec)] });
    await h.advanceTo(30_100);
    expect(h.decides()).toEqual([]);
    expect(h.engine.shownAt()?.getTime()).toBe(h.serverNow());
    await h.advanceTo(49_900);
    expect(h.decides()).toEqual([]);
    await h.advanceTo(50_100);
    expect(h.decides().map((r) => [r.body?.itemId, r.body?.preloadFor])).toEqual([['item-3', 's1']]);
    await h.advanceTo(59_900);
    expect(h.log.filter((l) => l.startsWith('program'))).toEqual(['program 1', 'program 2']);
    await h.advanceTo(60_100);
    expect(h.log.filter((l) => l.startsWith('program'))).toEqual(['program 1', 'program 2', 'program 3']);
    expect(h.decides()).toHaveLength(1);
    expect(h.progressOf('s2')).toHaveLength(1);
  });

  it('tunes in at endsAt after a tune-in into a slate', async () => {
    const h = await started({ at: 37 * sec, schedule: [program(1, 0, 30 * sec), program(2, 30 * sec, 30 * sec, { itemId: null, role: 'fallback' }), program(3, 60 * sec, 30 * sec)], playDecision: null });
    expect(shownOffset(h)).toBe(0);
    await h.advanceTo(60_100);
    expect(h.decides().map((r) => [r.body?.itemId, r.body?.preloadFor])).toEqual([['item-3', undefined]]);
    expect(Number(h.decides()[0]?.body?.positionTicks)).toBeLessThan(2_000_000);
  });
});

describe('session tracking', () => {
  it('ignores the replaced end of the session it re-tuned away from', async () => {
    const h = await started();
    await h.engine.goLive();
    await vi.advanceTimersByTimeAsync(0);
    h.emit('s1', 'replaced');
    expect(h.log.filter((l) => l.startsWith('ended'))).toEqual([]);
    expect(h.decides().map((r) => r.body?.preloadFor)).toEqual([undefined]);
  });

  it.each(['replaced', 'revoked', 'timeout'])('preload ended %s: preloads again at once inside the lead, never ends or re-tunes', async (reason) => {
    const h = await started();
    await h.advanceTo(21_000);
    h.emit('s2', reason);
    await vi.advanceTimersByTimeAsync(outPointTimerMs * 2);
    expect(h.decides().map((r) => r.body?.preloadFor)).toEqual(['s1', 's1']);
    expect(h.retuneNows()).toEqual([]);
    expect(h.log.some((l) => l.startsWith('ended'))).toBe(false);
  });

  it('preload timeout while paused keeps the pause and preloads again on resume', async () => {
    const h = await started();
    await h.advanceTo(21_000);
    h.engine.pause();
    h.emit('s2', 'timeout');
    await vi.advanceTimersByTimeAsync(5000);
    expect(h.decides()).toHaveLength(1);
    expect(h.log.at(-1)).toBe('state paused 0');
    await h.engine.resume();
    await vi.advanceTimersByTimeAsync(outPointTimerMs * 2);
    expect(h.decides().map((r) => r.body?.preloadFor)).toEqual(['s1', 's1']);
    expect(h.retuneNows()).toEqual([]);
  });

  it('current revoked re-tunes and shows the slate when now has an item-less program', async () => {
    const h = await started({ schedule: [program(1, 0, 30 * sec, { itemId: null, role: 'fallback' }), program(2, 30 * sec, 30 * sec)] });
    h.emit('s1', 'revoked');
    await vi.advanceTimersByTimeAsync(0);
    expect(h.retuneNows()).toHaveLength(1);
    expect(h.progressOf('s1')).toEqual([]);
    expect(h.container.querySelector<HTMLElement>('.stitch-slate')?.hidden).toBe(false);
    expect(h.log.some((l) => l.startsWith('ended'))).toBe(false);
  });

  it.each(['replaced', 'stopped'] as const)('current %s ends the engine with that reason', async (reason) => {
    const h = await started();
    h.emit('s1', reason);
    expect(h.log.at(-1)).toBe(`ended ${reason}`);
    await vi.advanceTimersByTimeAsync(30_000);
    expect(h.retuneNows()).toEqual([]);
  });

  it('current advanced without a swap re-tunes', async () => {
    const h = await started();
    h.emit('s1', 'advanced');
    await vi.advanceTimersByTimeAsync(0);
    expect(h.retuneNows()).toHaveLength(1);
  });

  it.each([401, 404])('a media %i of the current session re-tunes', async (status) => {
    const h = await started();
    h.mediaOf(h.visible())?.options.onFailure({ cause: 'http', status });
    await vi.advanceTimersByTimeAsync(0);
    expect(h.progressOf('s1')).toHaveLength(1);
    expect(h.retuneNows()).toHaveLength(1);
    expect(h.decides().map((r) => [r.body?.itemId, r.body?.preloadFor])).toEqual([['item-1', undefined]]);
  });

  it('current timeout while paused: on resume a new session of the program at the paused position', async () => {
    const h = await started();
    await h.advanceTo(21_000);
    h.engine.pause();
    h.emit('s1', 'timeout');
    await vi.advanceTimersByTimeAsync(60_000);
    expect(h.log.some((l) => l.startsWith('ended'))).toBe(false);
    await h.engine.resume();
    await vi.advanceTimersByTimeAsync(0);
    const last = h.decides().at(-1);
    expect(last?.body?.itemId).toBe('item-1');
    expect(last?.body?.preloadFor).toBeUndefined();
    expect(last?.body?.positionTicks).toBe(210_000_000);
    expect(h.retuneNows()).toEqual([]);
    h.emit('s2', 'replaced');
    expect(h.log.some((l) => l.startsWith('ended'))).toBe(false);
  });

  it('re-tunes to live when the resumed program is refused after a timeout', async () => {
    const h = await started();
    await h.advanceTo(21_000);
    h.engine.pause();
    h.emit('s1', 'timeout');
    await vi.advanceTimersByTimeAsync(60_000);
    h.server.decide = (body) => (body.itemId === 'item-1' ? problem(404, 'item.not_found') : json(200, decision('s7')));
    await h.engine.resume();
    await vi.advanceTimersByTimeAsync(0);
    expect(h.retuneNows()).toHaveLength(1);
    expect(h.decides().at(-1)?.body?.itemId).toBe('item-3');
    expect(h.log.at(-1)).toBe('state playing 0');
  });
});

describe('re-tune failures', () => {
  it('ends with gone when now answers 404 twice, retried after stallSeconds', async () => {
    const h = await started();
    h.server.now = () => problem(404, 'channel.not_found');
    void h.engine.goLive();
    await vi.advanceTimersByTimeAsync(0);
    expect(h.retuneNows()).toHaveLength(1);
    await vi.advanceTimersByTimeAsync(3900);
    expect(h.retuneNows()).toHaveLength(1);
    await vi.advanceTimersByTimeAsync(200);
    expect(h.retuneNows()).toHaveLength(2);
    expect(h.log.at(-1)).toBe('ended gone');
  });

  it('plays on when now answers 404 and then 200', async () => {
    const h = await started();
    const schedule = movies();
    let calls = 0;
    h.server.now = (at) => {
      calls += 1;
      const found = schedule.find((p) => Date.parse(p.startsAt) <= at && at < Date.parse(p.endsAt)) as ProgramView;
      return calls === 1 ? problem(404, 'channel.not_found') : { serverTime: iso(at), program: found, offsetMs: 0, next: null };
    };
    void h.engine.goLive();
    await vi.advanceTimersByTimeAsync(4100);
    expect(h.decides()).toHaveLength(1);
    expect(h.log.some((l) => l.startsWith('ended'))).toBe(false);
  });

  it.each([
    [401, 'auth.token_revoked', 'ended revoked'],
    [429, 'playback.limit_reached', 'ended limit'],
    [429, 'livetv.capacity', 'ended limit'],
    [429, 'playback.transcode_space', 'error playback.transcode_space'],
  ])('decide %i %s -> %s', async (status, code, expected) => {
    const h = await started();
    h.server.decide = () => problem(status, code);
    await h.engine.goLive();
    expect(h.log.at(-1)).toBe(expected);
  });

  it('now 401 auth.token_revoked ends with revoked', async () => {
    const h = await started();
    h.server.now = () => problem(401, 'auth.token_revoked');
    await h.engine.goLive();
    expect(h.log.at(-1)).toBe('ended revoked');
  });
});

describe('pause and timeshift', () => {
  it('emits paused before pause() returns and reports the pause', async () => {
    const h = await started();
    await h.advanceTo(10_000);
    h.engine.pause();
    expect(h.log.at(-1)).toBe('state paused 0');
    await vi.advanceTimersByTimeAsync(0);
    expect(h.progressOf('s1').at(-1)?.body).toEqual({ positionTicks: 100_000_000, paused: true });
  });

  it('resumes from the paused position without a re-tune and reports timeshift with the distance behind live', async () => {
    const h = await started();
    await h.advanceTo(10_000);
    h.engine.pause();
    await vi.advanceTimersByTimeAsync(5000);
    await h.engine.resume();
    expect(h.log.at(-1)).toBe('state timeshift 5000');
    expect(h.visible().el.currentTime).toBeCloseTo(10, 1);
    await vi.advanceTimersByTimeAsync(1000);
    expect(h.retuneNows()).toEqual([]);
    expect(h.visible().el.currentTime).toBeCloseTo(11, 1);
  });

  it('preloads the next program at its own out-point minus the lead in timeshift', async () => {
    const h = await started();
    await h.advanceTo(10_000);
    h.engine.pause();
    await vi.advanceTimersByTimeAsync(5000);
    await h.engine.resume();
    await h.advanceTo(24_900);
    expect(h.decides()).toEqual([]);
    await h.advanceTo(25_100);
    expect(h.decides().map((r) => r.body?.preloadFor)).toEqual(['s1']);
    await h.advanceTo(35_100);
    expect(h.log.filter((l) => l.startsWith('program'))).toEqual(['program 1', 'program 2']);
  });

  it('re-tunes when the next program is outside its decide window in timeshift', async () => {
    const h = await started();
    await h.advanceTo(10_000);
    h.engine.pause();
    await vi.advanceTimersByTimeAsync(5000);
    await h.engine.resume();
    h.server.decide = (body) => (body.preloadFor === undefined ? json(200, decision('s5')) : problem(404, 'item.not_found'));
    await h.advanceTo(25_100);
    expect(h.retuneNows()).toHaveLength(1);
    expect(h.decides().map((r) => [r.body?.itemId, r.body?.preloadFor])).toEqual([
      ['item-2', 's1'],
      ['item-1', undefined],
      ['item-2', 's5'],
    ]);
    expect(h.log.at(-1)).toBe('state playing 0');
    expect(h.container.querySelector<HTMLElement>('.stitch-slate')?.hidden).toBe(true);
  });

  it('goLive re-tunes to the planned position', async () => {
    const h = await started();
    await h.advanceTo(10_000);
    h.engine.pause();
    await vi.advanceTimersByTimeAsync(5000);
    await h.engine.resume();
    await h.engine.goLive();
    expect(h.retuneNows()).toHaveLength(1);
    expect(h.decides().map((r) => [r.body?.itemId, r.body?.positionTicks])).toEqual([['item-1', 150_000_000]]);
    expect(h.mediaOf(h.visible())?.loads.at(-1)?.startSeconds).toBe(15);
  });
});

describe('autoplay, mute and stop', () => {
  it('retries a refused autoplay muted and fires stitch-muted on the overlay', async () => {
    const h = setup();
    const events: unknown[] = [];
    stitchOverlayOf(h.engine)?.addEventListener(stitchMutedEvent, (e) => events.push((e as CustomEvent).detail));
    const first = firstVideo(h);
    first.rejectPlay = 'NotAllowedError';
    await h.engine.start();
    expect(h.visible().playCalls).toBe(2);
    expect(h.visible().el.muted).toBe(true);
    expect(h.standby().el.muted).toBe(true);
    expect(events).toEqual([{ muted: true }]);
  });

  it('an aborted play retries once the element can play and then plays', async () => {
    const h = setup();
    const first = firstVideo(h);
    first.rejectPlay = 'AbortError';
    await h.engine.start();
    await vi.advanceTimersByTimeAsync(0);
    expect(h.visible().playCalls).toBe(1);
    expect(h.log).toEqual(['program 1']);

    h.visible().el.dispatchEvent(new Event('canplay'));
    await vi.advanceTimersByTimeAsync(0);
    expect(h.visible().playCalls).toBe(2);
    expect(h.visible().el.muted).toBe(false);
    expect(h.log).toEqual(['program 1', 'firstFrame', 'state playing 0']);
  });

  it('a second abort after canplay reports paused with the cause, and resume plays', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    const h = setup();
    const video = firstVideo(h);
    video.rejectPlay = 'AbortError';
    await h.engine.start();
    video.rejectPlay = 'AbortError';
    video.el.dispatchEvent(new Event('canplay'));
    await vi.advanceTimersByTimeAsync(0);
    expect(h.log).toEqual(['program 1', 'state paused 0']);
    expect(warn).toHaveBeenCalledWith('stitch: play() refused', 'AbortError');

    await h.engine.resume();
    await vi.advanceTimersByTimeAsync(0);
    expect(h.visible().playCalls).toBe(3);
    expect(h.log).toContain('firstFrame');
    expect(h.log.at(-1)).toBe('state playing 0');
    warn.mockRestore();
  });

  it('plays only once the start seek ended and the element can play, never while hls.js seeks to the start', async () => {
    const h = setup();
    const video = firstVideo(h);
    video.holdStart = true;
    await h.engine.start();
    await vi.advanceTimersByTimeAsync(0);
    expect(video.playCalls).toBe(0);

    video.readyState = 4;
    video.el.dispatchEvent(new Event('canplay'));
    await vi.advanceTimersByTimeAsync(0);
    expect(video.playCalls).toBe(0);

    video.completeSeek();
    await vi.advanceTimersByTimeAsync(0);
    expect(video.playCalls).toBe(1);
    expect(h.log).toEqual(['program 1', 'firstFrame', 'state playing 0']);
  });

  it('a stop during the start seek never plays', async () => {
    const h = setup();
    const video = firstVideo(h);
    video.holdStart = true;
    await h.engine.start();
    await h.engine.stop();
    video.readyState = 4;
    video.completeSeek();
    await vi.advanceTimersByTimeAsync(0);
    expect(video.playCalls).toBe(0);
  });

  it('a play refused for another reason reports paused without a retry', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    const h = setup();
    const video = firstVideo(h);
    video.rejectPlay = 'NotSupportedError';
    await h.engine.start();
    await vi.advanceTimersByTimeAsync(0);
    expect(video.playCalls).toBe(1);
    expect(h.log).toEqual(['program 1', 'state paused 0']);
    expect(warn).toHaveBeenCalledWith('stitch: play() refused', 'NotSupportedError');
    warn.mockRestore();
  });

  it('a refused autoplay that stays refused muted reports paused', async () => {
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    const h = setup();
    const video = firstVideo(h);
    const play = video.el.play.bind(video.el);
    video.el.play = () => {
      video.rejectPlay = 'NotAllowedError';
      return play();
    };
    await h.engine.start();
    await vi.advanceTimersByTimeAsync(0);
    expect(video.playCalls).toBe(2);
    expect(video.el.muted).toBe(true);
    expect(h.log).toEqual(['program 1', 'state paused 0']);
    expect(warn).toHaveBeenCalledWith('stitch: play() refused', 'NotAllowedError');
    warn.mockRestore();
  });

  it('setMuted mutes both elements', async () => {
    const h = await started();
    h.engine.setMuted(true);
    expect(h.videos.map((v) => v.el.muted)).toEqual([true, true]);
  });

  it('stop deletes the preload before the current session and leaves the overlay children', async () => {
    const h = await started();
    await h.advanceTo(21_000);
    const overlay = stitchOverlayOf(h.engine) as HTMLElement;
    const child = document.createElement('p');
    overlay.append(child);
    const before = h.requests.length;
    await h.engine.stop();
    expect(h.requests.slice(before).map((r) => `${r.method} ${r.path}`)).toEqual([
      'DELETE /api/v1/sessions/s2',
      'POST /api/v1/sessions/s1/progress',
      'DELETE /api/v1/sessions/s1',
    ]);
    expect(overlay.children[0]).toBe(child);
    expect(h.container.querySelector('.stitch')).toBeNull();
    expect(h.medias.every((m) => m.destroyed)).toBe(true);
  });
});

describe('correction after a swap and measured direct-play latency', () => {
  async function swapWithStartDelay(h: Harness, delayMs: number) {
    await h.advanceTo(28_000);
    const incoming = h.standby();
    incoming.autoRoll = false;
    await h.advanceTo(30_000);
    for (let waited = 0; h.visible() !== incoming && waited < 1000; waited += outPointTimerMs) await vi.advanceTimersByTimeAsync(outPointTimerMs);
    expect(h.visible()).toBe(incoming);
    await vi.advanceTimersByTimeAsync(delayMs);
    incoming.roll();
    return incoming;
  }

  it('corrects the swapped-in program when it starts 600 ms late', async () => {
    const h = await started();
    const incoming = await swapWithStartDelay(h, 600);
    const planned = (h.serverNow() + outPointTimerMs - epoch - 30 * sec) / 1000;
    await vi.advanceTimersByTimeAsync(outPointTimerMs);
    expect(incoming.seeks).toHaveLength(1);
    expect(Math.abs((incoming.seeks[0] ?? 0) - planned)).toBeLessThanOrEqual(0.06);
  });

  it('does not correct a swap that starts 400 ms late', async () => {
    const h = await started();
    const incoming = await swapWithStartDelay(h, 400);
    await vi.advanceTimersByTimeAsync(6000);
    expect(incoming.seeks).toEqual([]);
  });

  it('does not correct a swapped-in program with 2 s or less left', async () => {
    const h = await started({ schedule: [program(1, 0, 30 * sec), program(2, 30 * sec, 2500), program(3, 32_500, 30 * sec)] });
    const incoming = await swapWithStartDelay(h, 600);
    await vi.advanceTimersByTimeAsync(1000);
    expect(incoming.seeks).toEqual([]);
  });

  it('direct play: the second correction adds the seek latency measured for the first', async () => {
    const h = await started({ autoRoll: false });
    h.visible().seekLatencyMs = 700;
    await vi.advanceTimersByTimeAsync(1500);
    h.visible().roll();
    const plannedFirst = (h.serverNow() + outPointTimerMs - epoch) / 1000;
    await vi.advanceTimersByTimeAsync(outPointTimerMs);
    expect(Math.abs((h.visible().seeks[0] ?? 0) - plannedFirst)).toBeLessThanOrEqual(0.06);
    await vi.advanceTimersByTimeAsync(700);
    const plannedSecond = (h.serverNow() + outPointTimerMs - epoch) / 1000;
    await vi.advanceTimersByTimeAsync(outPointTimerMs);
    expect(h.visible().seeks).toHaveLength(2);
    expect(Math.abs((h.visible().seeks[1] ?? 0) - (plannedSecond + 0.7))).toBeLessThanOrEqual(0.06);
    await vi.advanceTimersByTimeAsync(800);
    expect(Math.abs(shownOffset(h))).toBeLessThanOrEqual(100);
  });

  it('a swap correction in direct play adds the last measured seek latency of the engine', async () => {
    const h = await started({ autoRoll: false });
    h.visible().seekLatencyMs = 400;
    await vi.advanceTimersByTimeAsync(1500);
    h.visible().roll();
    await vi.advanceTimersByTimeAsync(2000);
    expect(h.visible().seeks).toHaveLength(1);
    const incoming = await swapWithStartDelay(h, 900);
    const planned = (h.serverNow() + outPointTimerMs - epoch - 30 * sec) / 1000;
    await vi.advanceTimersByTimeAsync(outPointTimerMs);
    expect(Math.abs((incoming.seeks[0] ?? 0) - (planned + 0.4))).toBeLessThanOrEqual(0.06);
  });

  it('the first correction after a re-tune in direct play adds the last measured seek latency', async () => {
    const h = await started({ autoRoll: false });
    h.visible().seekLatencyMs = 400;
    await vi.advanceTimersByTimeAsync(1500);
    h.visible().roll();
    await vi.advanceTimersByTimeAsync(2000);
    expect(h.visible().seeks).toHaveLength(1);
    await h.engine.goLive();
    const element = h.visible();
    await vi.advanceTimersByTimeAsync(900);
    element.roll();
    const planned = (h.serverNow() + outPointTimerMs - epoch) / 1000;
    await vi.advanceTimersByTimeAsync(outPointTimerMs);
    expect(element.seeks).toHaveLength(2);
    expect(Math.abs((element.seeks[1] ?? 0) - (planned + 0.4))).toBeLessThanOrEqual(0.06);
  });

  it('never corrects a swap in timeshift', async () => {
    const h = await started();
    await h.advanceTo(10_000);
    h.engine.pause();
    await vi.advanceTimersByTimeAsync(5000);
    await h.engine.resume();
    await h.advanceTo(33_000);
    const incoming = h.standby();
    incoming.autoRoll = false;
    await h.advanceTo(35_000);
    expect(h.visible()).toBe(incoming);
    await vi.advanceTimersByTimeAsync(600);
    incoming.roll();
    await vi.advanceTimersByTimeAsync(2000);
    expect(incoming.seeks).toEqual([]);
  });
});

describe('slate re-check', () => {
  const longSlate = () => [program(1, 0, 600 * sec, { itemId: null, role: 'fallback' }), program(2, 600 * sec, 30 * sec)];
  const nows = (h: Harness) => h.requests.filter((r) => r.path === '/api/v1/channels/c1/now');

  it('a second media failure of a program ends its session once and the re-check never tunes it again', async () => {
    const h = await started({ schedule: [program(1, 0, 600 * sec), program(2, 600 * sec, 30 * sec)] });
    h.mediaOf(h.visible())?.options.onFailure({ cause: 'http', status: 404 });
    await vi.advanceTimersByTimeAsync(0);
    expect(h.decides().map((r) => r.body?.itemId)).toEqual(['item-1']);
    h.mediaOf(h.visible())?.options.onFailure({ cause: 'media' });
    await vi.advanceTimersByTimeAsync(0);
    expect(h.container.querySelector<HTMLElement>('.stitch-slate')?.hidden).toBe(false);
    h.emitChannel('c1', 'programs');
    await vi.advanceTimersByTimeAsync(slateRecheckMs * 3);
    expect(nows(h).filter((r) => r.at === null).length).toBeGreaterThanOrEqual(4);
    expect(h.decides().map((r) => r.body?.itemId)).toEqual(['item-1']);
    expect(h.requests.filter((r) => r.method === 'DELETE').map((r) => r.path)).toEqual(['/api/v1/sessions/s2']);
    expect(h.log.some((l) => l.startsWith('ended') || l.startsWith('error'))).toBe(false);
  });

  it('tunes in when a programs event of the channel brings a program with an item', async () => {
    const schedule = longSlate();
    const h = await started({ schedule, playDecision: null });
    schedule[0] = program(10, 0, 600 * sec);
    h.emitChannel('c1', 'programs');
    await vi.advanceTimersByTimeAsync(0);
    expect(h.decides().map((r) => [r.body?.itemId, r.body?.preloadFor])).toEqual([['item-10', undefined]]);
    expect(h.mediaOf(h.visible())?.loads.at(-1)?.startSeconds).toBe(7);
    expect(h.container.querySelector<HTMLElement>('.stitch-slate')?.hidden).toBe(true);
    expect(h.log.filter((l) => l.startsWith('program'))).toEqual(['program 1', 'program 10']);
  });

  it('ignores channel events of other channels and other changes', async () => {
    const h = await started({ schedule: longSlate(), playDecision: null });
    h.emitChannel('c2', 'programs');
    h.emitChannel('c1', 'updated');
    await vi.advanceTimersByTimeAsync(0);
    expect(nows(h)).toEqual([]);
  });

  it('re-asks now every 60 s without a loop while the program stays item-less, then tunes in', async () => {
    const schedule = longSlate();
    const h = await started({ schedule, playDecision: null });
    await vi.advanceTimersByTimeAsync(slateRecheckMs - 100);
    expect(nows(h)).toEqual([]);
    await vi.advanceTimersByTimeAsync(200);
    expect(nows(h)).toHaveLength(1);
    h.emitChannel('c1', 'programs');
    await vi.advanceTimersByTimeAsync(slateRecheckMs);
    expect(nows(h)).toHaveLength(3);
    expect(h.decides()).toEqual([]);
    expect(h.container.querySelector<HTMLElement>('.stitch-slate')?.hidden).toBe(false);
    schedule[0] = program(10, 0, 600 * sec);
    await vi.advanceTimersByTimeAsync(slateRecheckMs);
    expect(h.decides().map((r) => r.body?.itemId)).toEqual(['item-10']);
    await vi.advanceTimersByTimeAsync(slateRecheckMs * 2);
    expect(h.decides()).toHaveLength(1);
  });
});

describe('volume, seek and picture in picture', () => {
  it('setVolume applies to the visible and the standby element and to the element loaded after the next swap', async () => {
    const h = await started();
    h.engine.setVolume(0.3);
    expect(h.videos.map((v) => [v.el.volume, v.el.muted])).toEqual([
      [0.3, false],
      [0.3, false],
    ]);

    await h.advanceTo(30_060);
    const outgoing = firstVideo(h);
    expect(h.standby()).toBe(outgoing);
    for (const video of h.videos) video.el.volume = 1;
    const loads = h.medias.filter((m) => m.video === outgoing.el).flatMap((m) => m.loads).length;
    await h.advanceTo(51_000);
    expect(h.medias.filter((m) => m.video === outgoing.el).flatMap((m) => m.loads)).toHaveLength(loads + 1);
    expect(outgoing.el.volume).toBe(0.3);
  });

  it('setVolume(0) mutes both elements and a later volume unmutes them', async () => {
    const h = await started();
    h.engine.setVolume(0);
    expect(h.videos.map((v) => [v.el.volume, v.el.muted])).toEqual([
      [0, true],
      [0, true],
    ]);
    h.engine.setVolume(0.5);
    expect(h.videos.map((v) => [v.el.volume, v.el.muted])).toEqual([
      [0.5, false],
      [0.5, false],
    ]);
  });

  it('cannot seek: no range, seekTo leaves both elements where they are, no picture-in-picture element', async () => {
    const h = await started();
    await h.advanceTo(12_000);
    const before = h.videos.map((v) => [v.el.currentTime, v.seeks.length]);
    const sent = h.requests.length;
    expect(h.engine.canSeek).toBe(false);
    expect(h.engine.seekRange()).toBeNull();
    await h.engine.seekTo(new Date(epoch + 2000));
    expect(h.videos.map((v) => [v.el.currentTime, v.seeks.length])).toEqual(before);
    expect(h.requests).toHaveLength(sent);
    expect(h.engine.pictureInPictureElement()).toBeNull();
  });
});
