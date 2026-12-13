import { afterEach, describe, expect, it, vi } from 'vitest';
import { ApiError } from '../api/problem';
import { backoffMs, PlaybackMachine, type DecideInput, type DecideResponse, type PlayerView } from './playbackMachine';
import type { SessionView } from './progress';

afterEach(() => {
  vi.useRealTimers();
});

function decision(overrides: Partial<DecideResponse> = {}): DecideResponse {
  return {
    sessionId: 's-1',
    mode: 'directPlay',
    reasons: [],
    streamUrl: 'api/v1/files/f-1?st=a',
    subtitles: [],
    startPositionTicks: 0,
    audioTracks: [],
    subtitleTracks: [],
    audioStreamId: null,
    subtitleStreamId: null,
    subtitleBurned: false,
    ...overrides,
  };
}

const session = (state: SessionView['state'], extra: Partial<SessionView> = {}): SessionView => ({ id: 's-1', itemId: 'i-1', mode: 'directPlay', state, ...extra });
const apiError = (status: number, code: string) => new ApiError({ status, code });

/** Automat mit Fälschungen: `decide` und `GET /sessions/{id}` per Warteschlange, `load` und Reporter protokolliert. */
function harness(options: { decides?: (DecideResponse | Error | Promise<DecideResponse>)[]; sessions?: (SessionView | null | Error)[] } = {}) {
  const decides = [...(options.decides ?? [decision()])];
  const sessions = [...(options.sessions ?? [])];
  const calls = {
    decide: [] as DecideInput[],
    get: [] as string[],
    stop: [] as string[],
    load: [] as { url: string; startTicks: number }[],
    reports: [] as string[],
    reporterStopped: 0,
  };
  const views: PlayerView[] = [];
  let position = 0;
  let reporter: { onSession: (s: SessionView) => void; onError: (e: unknown) => void } | undefined;
  const machine = new PlaybackMachine({
    decide: (input) => {
      calls.decide.push(input);
      const next = decides.shift() ?? decision();
      if (next instanceof Promise) return next;
      return next instanceof Error ? Promise.reject(next) : Promise.resolve(next);
    },
    getSession: (id) => {
      calls.get.push(id);
      const next = sessions.shift();
      if (next === undefined) return Promise.resolve(session('active'));
      return next instanceof Error ? Promise.reject(next) : Promise.resolve(next);
    },
    stopSession: (id) => {
      calls.stop.push(id);
      return Promise.resolve();
    },
    load: (d, startTicks) => {
      calls.load.push({ url: d.streamUrl, startTicks });
    },
    position: () => position,
    startReporter: (sessionId, handlers) => {
      reporter = handlers;
      return {
        report: (reason) => {
          calls.reports.push(`${sessionId}:${reason ?? 'manual'}:${String(position)}`);
          return Promise.resolve();
        },
        stop: () => {
          calls.reporterStopped += 1;
        },
      };
    },
    onView: (view) => views.push(view),
  });
  return {
    machine,
    calls,
    views,
    last: () => views.at(-1),
    setPosition: (ticks: number) => {
      position = ticks;
    },
    reporter: () => reporter,
  };
}

/** `decide` answer the test releases by hand (a change that is still pending). */
function pending() {
  let resolve: (value: DecideResponse) => void = () => undefined;
  let reject: (error: Error) => void = () => undefined;
  const promise = new Promise<DecideResponse>((res, rej) => {
    resolve = res;
    reject = rej;
  });
  return { promise, resolve, reject };
}

const settle = async () => {
  for (let i = 0; i < 10; i++) await Promise.resolve();
};

describe('PlaybackMachine: Start', () => {
  it('startet mit decide ab der gespeicherten Position und lädt ab startPositionTicks', async () => {
    const h = harness({ decides: [decision({ startPositionTicks: 600_000_000 })] });
    await h.machine.start(600_000_000);
    expect(h.calls.decide).toEqual([{ positionTicks: 600_000_000 }]);
    expect(h.calls.load).toEqual([{ url: 'api/v1/files/f-1?st=a', startTicks: 600_000_000 }]);
    expect(h.last()?.kind).toBe('playing');
  });

  it('429 beim Start: Limit- bzw. Platz-Meldung mit erneutem Versuch, sonst failed', async () => {
    const limit = harness({ decides: [apiError(429, 'playback.limit_reached')] });
    await limit.machine.start();
    expect(limit.last()).toEqual({ kind: 'message', message: 'limit', canRetry: true });
    await limit.machine.retry();
    expect(limit.calls.decide).toHaveLength(2);
    expect(limit.last()?.kind).toBe('playing');

    const space = harness({ decides: [apiError(429, 'playback.transcode_space')] });
    await space.machine.start();
    expect(space.last()).toEqual({ kind: 'message', message: 'transcodeSpace', canRetry: true });

    const other = harness({ decides: [apiError(400, 'playback.profile_invalid')] });
    await other.machine.start();
    expect(other.last()?.kind).toBe('failed');
  });
});

describe('PlaybackMachine: Ablauf nach einem Abspielfehler (ARCHITECTURE §7, D35)', () => {
  it('active: einmal dieselbe URL ab der letzten Position, zweiter Fehler → decide mit sessionId, dritter → Backoff', async () => {
    vi.useFakeTimers();
    const h = harness({ decides: [decision(), decision({ streamUrl: 'api/v1/files/f-1?st=b' })] });
    await h.machine.start();
    h.setPosition(1_200_000_000);
    h.machine.fail({ cause: 'http', status: 401 });
    await settle();
    expect(h.calls.get).toEqual(['s-1']);
    expect(h.calls.load.at(-1)).toEqual({ url: 'api/v1/files/f-1?st=a', startTicks: 1_200_000_000 });
    expect(h.calls.decide).toHaveLength(1);

    h.machine.fail({ cause: 'media' });
    await settle();
    expect(h.calls.decide.at(-1)).toEqual({ sessionId: 's-1', positionTicks: 1_200_000_000 });
    expect(h.calls.load.at(-1)).toEqual({ url: 'api/v1/files/f-1?st=b', startTicks: 1_200_000_000 });

    h.machine.fail({ cause: 'stall' });
    await settle();
    expect(h.last()).toEqual({ kind: 'waiting', delayMs: 1000 });
    await vi.advanceTimersByTimeAsync(1000);
    await settle();
    // Nach dem Warten: erneut GET, dann frische URLs.
    expect(h.calls.get).toHaveLength(4);
    expect(h.calls.decide).toHaveLength(3);
  });

  it('Neustart des Servers während Direct Play: GET scheitert, nach dem Backoff gleiche URL an gleicher Position (M-5)', async () => {
    vi.useFakeTimers();
    const h = harness({ sessions: [new TypeError('offline'), session('active')] });
    await h.machine.start();
    h.setPosition(3_000_000_000);
    h.machine.fail({ cause: 'media' });
    await settle();
    expect(h.last()).toEqual({ kind: 'waiting', delayMs: 1000 });
    await vi.advanceTimersByTimeAsync(1000);
    await settle();
    expect(h.calls.load.at(-1)).toEqual({ url: 'api/v1/files/f-1?st=a', startTicks: 3_000_000_000 });
    expect(h.calls.decide).toHaveLength(1);
    expect(h.last()?.kind).toBe('playing');
  });

  it('GET scheitert immer: Backoff wächst bis 60 s', async () => {
    expect([0, 1, 2, 3, 4, 5, 6, 10].map(backoffMs)).toEqual([1000, 2000, 4000, 8000, 16000, 32000, 60000, 60000]);
    vi.useFakeTimers();
    const h = harness({ sessions: Array.from({ length: 8 }, () => new TypeError('offline')) });
    await h.machine.start();
    h.machine.fail({ cause: 'media' });
    await settle();
    for (let i = 0; i < 7; i++) {
      await vi.advanceTimersByTimeAsync(60_000);
      await settle();
    }
    const delays = h.views.filter((v) => v.kind === 'waiting').map((v) => v.delayMs);
    expect(delays).toEqual([1000, 2000, 4000, 8000, 16000, 32000, 60000, 60000]);
  });

  it('weitere Fehler während der Prüfung zählen nicht', async () => {
    const h = harness();
    await h.machine.start();
    h.machine.fail({ cause: 'http', status: 429 });
    h.machine.fail({ cause: 'http', status: 429 });
    h.machine.fail({ cause: 'stall' });
    await settle();
    expect(h.calls.get).toHaveLength(1);
  });

  it.each([
    { name: 'dormant ohne blockedBy (N-7) → gleiche URL', session: session('dormant'), expect: 'reload' },
    { name: 'dormant + limit → Limit-Meldung', session: session('dormant', { blockedBy: 'limit' }), expect: { kind: 'message', message: 'limit', canRetry: true } },
    {
      name: 'dormant + transcode_space → Platz-Meldung',
      session: session('dormant', { blockedBy: 'transcode_space' }),
      expect: { kind: 'message', message: 'transcodeSpace', canRetry: true },
    },
    { name: 'ended + replaced → Meldung ohne Neustart', session: session('ended', { endReason: 'replaced' }), expect: { kind: 'message', message: 'replaced', canRetry: false } },
    { name: 'ended + stopped (Admin-Stopp) → Meldung', session: session('ended', { endReason: 'stopped' }), expect: { kind: 'message', message: 'stopped', canRetry: false } },
    { name: 'ended + revoked → Anmeldung', session: session('ended', { endReason: 'revoked' }), expect: { kind: 'signIn' } },
    { name: 'ended + timeout → decide mit Position', session: session('ended', { endReason: 'timeout' }), expect: 'restart' },
    { name: 'unbekannte Session (404) → decide mit Position', session: null, expect: 'restart' },
  ])('$name', async ({ session: found, expect: expected }) => {
    const h = harness({ sessions: [found], decides: [decision(), decision({ sessionId: 's-2', streamUrl: 'api/v1/files/f-1?st=new' })] });
    await h.machine.start();
    h.setPosition(900_000_000);
    h.machine.fail({ cause: 'http', status: 401 });
    await settle();
    if (expected === 'reload') {
      expect(h.calls.load.at(-1)).toEqual({ url: 'api/v1/files/f-1?st=a', startTicks: 900_000_000 });
      expect(h.calls.decide).toHaveLength(1);
    } else if (expected === 'restart') {
      expect(h.calls.decide.at(-1)).toEqual({ positionTicks: 900_000_000 });
      expect(h.calls.load.at(-1)).toEqual({ url: 'api/v1/files/f-1?st=new', startTicks: 0 });
      expect(h.machine.sessionId).toBe('s-2');
    } else {
      expect(h.last()).toEqual(expected);
      expect(h.calls.decide).toHaveLength(1);
      expect(h.calls.load).toHaveLength(1);
    }
  });

  it('404 auf Medien (Grabstein) bei aktiver Session → decide mit sessionId, scheitert das → nicht mehr verfügbar', async () => {
    const ok = harness({ decides: [decision(), decision({ streamUrl: 'api/v1/files/f-2?st=c' })] });
    await ok.machine.start();
    ok.machine.fail({ cause: 'http', status: 404 });
    await settle();
    expect(ok.calls.decide.at(-1)).toEqual({ sessionId: 's-1', positionTicks: 0 });
    expect(ok.calls.load.at(-1)?.url).toBe('api/v1/files/f-2?st=c');

    const gone = harness({ decides: [decision(), apiError(409, 'playback.not_playable')] });
    await gone.machine.start();
    gone.machine.fail({ cause: 'http', status: 404 });
    await settle();
    expect(gone.last()).toEqual({ kind: 'message', message: 'unavailable', canRetry: true });
  });

  it('nach Fortschritt beginnt der Ablauf wieder mit derselben URL', async () => {
    const h = harness();
    await h.machine.start();
    h.machine.fail({ cause: 'media' });
    await settle();
    h.machine.progressed();
    h.machine.fail({ cause: 'media' });
    await settle();
    expect(h.calls.decide).toHaveLength(1);
    expect(h.calls.load).toHaveLength(3);
  });
});

describe('PlaybackMachine: SSE und Progress', () => {
  it('SSE session beendet (replaced, stopped) → Meldung ohne Fehler und ohne GET; fremde Session zählt nicht', async () => {
    const h = harness();
    await h.machine.start();
    h.machine.ended('other', 'replaced');
    expect(h.last()?.kind).toBe('playing');
    h.machine.ended('s-1', 'stopped');
    await settle();
    expect(h.last()).toEqual({ kind: 'message', message: 'stopped', canRetry: false });
    expect(h.calls.get).toHaveLength(0);
    expect(h.calls.decide).toHaveLength(1);
    expect(h.calls.reporterStopped).toBe(1);

    const replaced = harness();
    await replaced.machine.start();
    replaced.machine.ended('s-1', 'replaced');
    await settle();
    expect(replaced.last()).toEqual({ kind: 'message', message: 'replaced', canRetry: false });
  });

  it('session ended advanced shows the replaced message without a restart and stops the reporter', async () => {
    const sse = harness();
    await sse.machine.start();
    sse.machine.ended('s-1', 'advanced');
    await settle();
    expect(sse.last()).toEqual({ kind: 'message', message: 'replaced', canRetry: false });
    expect(sse.calls.decide).toHaveLength(1);
    expect(sse.calls.load).toHaveLength(1);
    expect(sse.calls.reporterStopped).toBe(1);

    const failed = harness({ sessions: [session('ended', { endReason: 'advanced' })] });
    await failed.machine.start();
    failed.machine.fail({ cause: 'http', status: 401 });
    await settle();
    expect(failed.last()).toEqual({ kind: 'message', message: 'replaced', canRetry: false });
    expect(failed.calls.decide).toHaveLength(1);
    expect(failed.calls.reporterStopped).toBe(1);
  });

  it('SSE revoked → Anmeldung; timeout wartet auf den nächsten Fehler', async () => {
    const h = harness();
    await h.machine.start();
    h.machine.ended('s-1', 'timeout');
    expect(h.last()?.kind).toBe('playing');
    h.machine.ended('s-1', 'revoked');
    await settle();
    expect(h.last()).toEqual({ kind: 'signIn' });
  });

  it('Progress meldet ended → wie SSE; abgelehnter Progress (404) → Ablauf nach dem Fehler', async () => {
    const h = harness({ sessions: [null] });
    await h.machine.start();
    h.reporter()?.onError(new Response(null, { status: 404 }));
    await settle();
    expect(h.calls.get).toEqual(['s-1']);
    expect(h.calls.decide).toHaveLength(2);

    const ended = harness();
    await ended.machine.start();
    ended.reporter()?.onSession(session('ended', { endReason: 'replaced' }));
    await settle();
    expect(ended.last()).toEqual({ kind: 'message', message: 'replaced', canRetry: false });
  });
});

describe('PlaybackMachine: Spurwechsel und Verlassen', () => {
  it('Spurwechsel ruft decide mit sessionId, Spur und Position; gleiche URL lädt nicht neu', async () => {
    const h = harness({
      decides: [decision(), decision({ subtitleStreamId: 'sub-1' }), decision({ mode: 'transcode', streamUrl: 'api/v1/stream/s-1/t/master.m3u8', subtitleBurned: true })],
    });
    await h.machine.start();
    h.setPosition(500_000_000);
    await h.machine.changeTracks({ subtitleStreamId: 'sub-1' });
    expect(h.calls.decide.at(-1)).toEqual({ sessionId: 's-1', positionTicks: 500_000_000, subtitleStreamId: 'sub-1' });
    expect(h.calls.load).toHaveLength(1);
    expect(h.last()).toMatchObject({ kind: 'playing', decision: { subtitleStreamId: 'sub-1' } });

    await h.machine.changeTracks({ subtitleStreamId: 'pgs-1' });
    expect(h.calls.load.at(-1)).toEqual({ url: 'api/v1/stream/s-1/t/master.m3u8', startTicks: 500_000_000 });
  });

  it('Spurwechsel mit 429 wirft an den Aufrufer, die Wiedergabe läuft weiter', async () => {
    const h = harness({ decides: [decision(), apiError(429, 'playback.limit_reached')] });
    await h.machine.start();
    await expect(h.machine.changeTracks({ subtitleOff: true })).rejects.toBeInstanceOf(ApiError);
    expect(h.last()?.kind).toBe('playing');
    expect(h.calls.load).toHaveLength(1);
  });

  it('Qualitätswahl: decide mit sessionId, Position und maxResolution; neue URL lädt neu, gilt auch für späteres decide', async () => {
    const transcode = decision({ mode: 'transcode', streamUrl: 'api/v1/stream/s-1/t/master.m3u8' });
    const h = harness({ decides: [decision(), transcode, transcode, transcode], sessions: [session('active'), session('active')] });
    await h.machine.start();
    h.setPosition(300_000_000);
    await h.machine.changeQuality('720p');
    expect(h.calls.decide.at(-1)).toEqual({ sessionId: 's-1', positionTicks: 300_000_000, maxResolution: '720p' });
    expect(h.calls.load.at(-1)).toEqual({ url: 'api/v1/stream/s-1/t/master.m3u8', startTicks: 300_000_000 });
    expect(h.machine.quality).toBe('720p');

    await h.machine.changeTracks({ subtitleOff: true });
    expect(h.calls.decide.at(-1)).toEqual({ sessionId: 's-1', positionTicks: 300_000_000, subtitleOff: true, maxResolution: '720p' });
    expect(h.calls.load).toHaveLength(2);

    await h.machine.changeQuality(null);
    expect(h.calls.decide.at(-1)).toEqual({ sessionId: 's-1', positionTicks: 300_000_000 });
    expect(h.machine.quality).toBeNull();
  });

  it('an output change decides again with sessionId and the position and reloads a new stream', async () => {
    const transcode = decision({ mode: 'transcode', streamUrl: 'api/v1/stream/s-1/t/master.m3u8' });
    const h = harness({ decides: [decision(), transcode] });
    await h.machine.start();
    h.setPosition(420_000_000);

    await h.machine.changeOutput();

    expect(h.calls.decide).toEqual([{}, { sessionId: 's-1', positionTicks: 420_000_000 }]);
    expect(h.calls.load.at(-1)).toEqual({ url: 'api/v1/stream/s-1/t/master.m3u8', startTicks: 420_000_000 });
  });

  it('an output change before the first decision or after leaving decides nothing', async () => {
    const h = harness();
    await h.machine.changeOutput();
    expect(h.calls.decide).toEqual([]);
    await h.machine.start();
    await h.machine.leave();
    await h.machine.changeOutput();
    expect(h.calls.decide).toHaveLength(1);
  });

  it('Qualitätswahl scheitert: wirft, alte Qualität und Wiedergabe bleiben', async () => {
    const h = harness({ decides: [decision(), apiError(429, 'playback.limit_reached'), decision()] });
    await h.machine.start();
    await expect(h.machine.changeQuality('480p')).rejects.toBeInstanceOf(ApiError);
    expect(h.machine.quality).toBeNull();
    expect(h.last()?.kind).toBe('playing');
    expect(h.calls.load).toHaveLength(1);
    await h.machine.changeTracks({ subtitleOff: true });
    expect(h.calls.decide.at(-1)).toEqual({ sessionId: 's-1', positionTicks: 0, subtitleOff: true });
  });

  it('Verlassen: letzter Progress, dann DELETE; danach keine Reaktion mehr', async () => {
    const h = harness();
    await h.machine.start();
    h.setPosition(700_000_000);
    await h.machine.leave();
    expect(h.calls.reports).toEqual(['s-1:manual:700000000']);
    expect(h.calls.stop).toEqual(['s-1']);
    expect(h.calls.reporterStopped).toBe(1);
    h.machine.fail({ cause: 'media' });
    await settle();
    expect(h.calls.get).toHaveLength(0);
  });
});

describe('PlaybackMachine: pending track or quality change', () => {
  const remux = (revision: string) => decision({ mode: 'remux', streamUrl: `api/v1/stream/s-1/${revision}/master.m3u8` });

  it('a 404 of the old URL while changeTracks waits for decide does not start the flow D35; afterwards failures count again', async () => {
    const change = pending();
    const h = harness({ decides: [remux('r1'), change.promise], sessions: [session('active')] });
    await h.machine.start();
    h.setPosition(400_000_000);
    const done = h.machine.changeTracks({ audioStreamId: 'a-2' });
    await settle();
    h.machine.fail({ cause: 'http', status: 404 });
    await settle();
    expect(h.calls.get).toEqual([]);
    expect(h.last()?.kind).toBe('playing');

    change.resolve(remux('r2'));
    await done;
    expect(h.calls.load.at(-1)).toEqual({ url: 'api/v1/stream/s-1/r2/master.m3u8', startTicks: 400_000_000 });
    expect(h.calls.get).toEqual([]);

    h.machine.fail({ cause: 'http', status: 401 });
    await settle();
    expect(h.calls.get).toEqual(['s-1']);
    expect(h.calls.load.at(-1)).toEqual({ url: 'api/v1/stream/s-1/r2/master.m3u8', startTicks: 400_000_000 });
  });

  it('a 404 while changeQuality waits does not start the flow D35 either', async () => {
    const change = pending();
    const h = harness({ decides: [remux('r1'), change.promise] });
    await h.machine.start();
    const done = h.machine.changeQuality('720p');
    await settle();
    h.machine.fail({ cause: 'http', status: 404 });
    change.resolve(remux('r2'));
    await done;
    expect(h.calls.get).toEqual([]);
    expect(h.calls.load.map((l) => l.url)).toEqual(['api/v1/stream/s-1/r1/master.m3u8', 'api/v1/stream/s-1/r2/master.m3u8']);
  });

  it('decide fails: the old URL keeps playing and a failure held back meanwhile starts the flow D35 afterwards', async () => {
    const change = pending();
    const h = harness({ decides: [remux('r1'), change.promise], sessions: [session('active')] });
    await h.machine.start();
    h.setPosition(200_000_000);
    const done = h.machine.changeTracks({ audioStreamId: 'a-2' });
    await settle();
    h.machine.fail({ cause: 'stall' });
    await settle();
    expect(h.calls.get).toEqual([]);
    change.reject(apiError(429, 'playback.limit_reached'));
    await expect(done).rejects.toBeInstanceOf(ApiError);
    await settle();
    expect(h.calls.get).toEqual(['s-1']);
    expect(h.calls.load.at(-1)).toEqual({ url: 'api/v1/stream/s-1/r1/master.m3u8', startTicks: 200_000_000 });
  });

  it('same URL and mode (text subtitle on direct play): no reload, a failure held back meanwhile is handled', async () => {
    const change = pending();
    const h = harness({ decides: [decision(), change.promise], sessions: [session('active')] });
    await h.machine.start();
    const done = h.machine.changeTracks({ subtitleStreamId: 'sub-2' });
    await settle();
    h.machine.fail({ cause: 'media' });
    change.resolve(decision({ subtitleStreamId: 'sub-2' }));
    await done;
    await settle();
    expect(h.calls.get).toEqual(['s-1']);
    expect(h.calls.load).toHaveLength(2);
    expect(h.last()).toMatchObject({ kind: 'playing', decision: { subtitleStreamId: 'sub-2' } });
  });

  it('reloads when only the streamUrl changes (new revision, same mode)', async () => {
    const h = harness({ decides: [remux('r1'), remux('r2')] });
    await h.machine.start();
    h.setPosition(100_000_000);
    await h.machine.changeTracks({ audioStreamId: 'a-2' });
    expect(h.calls.decide.at(-1)).toEqual({ sessionId: 's-1', positionTicks: 100_000_000, audioStreamId: 'a-2' });
    expect(h.calls.load).toEqual([
      { url: 'api/v1/stream/s-1/r1/master.m3u8', startTicks: 0 },
      { url: 'api/v1/stream/s-1/r2/master.m3u8', startTicks: 100_000_000 },
    ]);
  });

  it('reloads when only the mode changes (same streamUrl)', async () => {
    const url = 'api/v1/stream/s-1/r1/master.m3u8';
    const h = harness({ decides: [decision({ mode: 'remux', streamUrl: url }), decision({ mode: 'transcode', streamUrl: url })] });
    await h.machine.start();
    await h.machine.changeQuality('480p');
    expect(h.calls.load.map((l) => l.url)).toEqual([url, url]);
    expect(h.last()).toMatchObject({ kind: 'playing', decision: { mode: 'transcode' } });
  });
});

describe('PlaybackMachine: decode error fallback (D157 (10))', () => {
  const remux = decision({ mode: 'remux', streamUrl: 'api/v1/stream/s-1/r1/master.m3u8' });
  const transcode = decision({ mode: 'transcode', reasons: ['client_decode_error'], streamUrl: 'api/v1/stream/s-1/t1/master.m3u8' });

  it('the first decode error in remux sends one fallback decide at the position without the session check and loads the transcode there', async () => {
    const h = harness({ decides: [remux, transcode] });
    await h.machine.start();
    h.setPosition(900_000_000);
    h.machine.fail({ cause: 'decode' });
    await settle();

    expect(h.calls.get).toEqual([]);
    expect(h.calls.decide).toEqual([{}, { sessionId: 's-1', positionTicks: 900_000_000, fallback: 'decodeError' }]);
    expect(h.calls.load.at(-1)).toEqual({ url: 'api/v1/stream/s-1/t1/master.m3u8', startTicks: 900_000_000 });
    expect(h.last()).toMatchObject({ kind: 'playing', decision: { mode: 'transcode' } });
  });

  it('a decode error in direct play falls back too and keeps the chosen quality', async () => {
    const h = harness({ decides: [decision(), decision({ streamUrl: 'api/v1/files/f-1?st=b' }), transcode] });
    await h.machine.start();
    await h.machine.changeQuality('720p');
    h.setPosition(5);
    h.machine.fail({ cause: 'decode' });
    await settle();
    expect(h.calls.decide.at(-1)).toEqual({ sessionId: 's-1', positionTicks: 5, fallback: 'decodeError', maxResolution: '720p' });
    expect(h.last()).toMatchObject({ kind: 'playing', decision: { mode: 'transcode' } });
  });

  it('a second decode error of the session, now transcoding, runs the flow D35 and sends no second fallback', async () => {
    const h = harness({ decides: [remux, transcode], sessions: [session('active')] });
    await h.machine.start();
    h.setPosition(900_000_000);
    h.machine.fail({ cause: 'decode' });
    await settle();
    h.setPosition(950_000_000);
    h.machine.fail({ cause: 'decode' });
    await settle();

    expect(h.calls.get).toEqual(['s-1']);
    expect(h.calls.decide.filter((d) => d.fallback !== undefined)).toHaveLength(1);
    expect(h.calls.load.at(-1)).toEqual({ url: 'api/v1/stream/s-1/t1/master.m3u8', startTicks: 950_000_000 });
  });

  it('a second decode error in the same session after the server kept remuxing runs the flow D35', async () => {
    const h = harness({ decides: [remux, remux], sessions: [session('active')] });
    await h.machine.start();
    h.machine.fail({ cause: 'decode' });
    await settle();
    h.machine.fail({ cause: 'decode' });
    await settle();
    expect(h.calls.get).toEqual(['s-1']);
    expect(h.calls.decide.filter((d) => d.fallback !== undefined)).toHaveLength(1);
  });

  it('a decode error during a pending track change is held back and replayed as the fallback when the old URL stays', async () => {
    const change = pending();
    const h = harness({ decides: [remux, change.promise, transcode] });
    await h.machine.start();
    h.setPosition(300_000_000);
    const done = h.machine.changeTracks({ subtitleStreamId: 'sub-2' });
    await settle();
    h.machine.fail({ cause: 'decode' });
    await settle();
    expect(h.calls.decide).toHaveLength(2);

    change.resolve({ ...remux, subtitleStreamId: 'sub-2' });
    await done;
    await settle();
    expect(h.calls.get).toEqual([]);
    expect(h.calls.decide.at(-1)).toEqual({ sessionId: 's-1', positionTicks: 300_000_000, fallback: 'decodeError' });
    expect(h.last()).toMatchObject({ kind: 'playing', decision: { mode: 'transcode' } });
  });

  it('a 429 on the fallback shows the limit message and its retry sends the fallback again', async () => {
    const h = harness({ decides: [remux, apiError(429, 'playback.limit_reached'), transcode] });
    await h.machine.start();
    h.setPosition(700_000_000);
    h.machine.fail({ cause: 'decode' });
    await settle();
    expect(h.last()).toEqual({ kind: 'message', message: 'limit', canRetry: true });

    await h.machine.retry();
    expect(h.calls.get).toEqual([]);
    expect(h.calls.decide.slice(1)).toEqual([
      { sessionId: 's-1', positionTicks: 700_000_000, fallback: 'decodeError' },
      { sessionId: 's-1', positionTicks: 700_000_000, fallback: 'decodeError' },
    ]);
    expect(h.calls.load.at(-1)).toEqual({ url: 'api/v1/stream/s-1/t1/master.m3u8', startTicks: 700_000_000 });
  });

  it('a refused fallback without a message falls back to the flow D35', async () => {
    const h = harness({ decides: [remux, apiError(409, 'playback.session_not_replaceable')], sessions: [session('active')] });
    await h.machine.start();
    h.machine.fail({ cause: 'decode' });
    await settle();
    expect(h.calls.get).toEqual(['s-1']);
    expect(h.calls.load.at(-1)).toEqual({ url: 'api/v1/stream/s-1/r1/master.m3u8', startTicks: 0 });
  });
});
