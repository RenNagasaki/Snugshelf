import { afterEach, describe, expect, it, vi } from 'vitest';
import type { HlsConfig, LoadPolicy } from 'hls.js';
import { hlsConfig, retryUnless4xx, type HlsErrorData, type HlsLike, type HlsModule } from './hls';
import { createMediaEngine, type EngineTimers, type MediaElementLike, type MediaFailure } from './mediaEngine';

afterEach(() => {
  vi.useRealTimers();
});

/** `<video>`-Ersatz: Zeit, Pause und Ereignisse von Hand. */
function fakeVideo(options: { nativeHls?: boolean } = {}) {
  const listeners = new Map<string, Set<() => void>>();
  const video = {
    src: '',
    currentTime: 0,
    paused: true,
    ended: false,
    error: null as { code: number } | null,
    play: vi.fn(() => {
      video.paused = false;
      return Promise.resolve();
    }),
    load: vi.fn(),
    removeAttribute: vi.fn((name: string) => {
      if (name === 'src') video.src = '';
    }),
    canPlayType: (type: string) => (options.nativeHls === true && type === 'application/vnd.apple.mpegurl' ? 'maybe' : ''),
    addEventListener: (type: string, fn: () => void) => {
      if (!listeners.has(type)) listeners.set(type, new Set());
      listeners.get(type)?.add(fn);
    },
    removeEventListener: (type: string, fn: () => void) => {
      listeners.get(type)?.delete(fn);
    },
    fire: (type: string) => {
      for (const fn of [...(listeners.get(type) ?? [])]) fn();
    },
    count: () => [...listeners.values()].reduce((n, s) => n + s.size, 0),
  };
  return video satisfies MediaElementLike;
}

/** hls.js-Ersatz: zeichnet Aufrufe auf, `emit` löst `hlsError` aus. */
function fakeHls(supported = true) {
  const instances: {
    config: Partial<HlsConfig>;
    source?: string;
    stopped: number;
    recovered: number;
    destroyed: boolean;
    emit: (data: HlsErrorData) => void;
  }[] = [];
  const module: HlsModule = {
    isSupported: () => supported,
    create: (config) => {
      const listeners: ((event: 'hlsError', data: HlsErrorData) => void)[] = [];
      const record: (typeof instances)[number] = {
        config,
        stopped: 0,
        recovered: 0,
        destroyed: false,
        emit: (data) => {
          for (const l of listeners) l('hlsError', data);
        },
      };
      instances.push(record);
      const hls: HlsLike = {
        loadSource: (url) => {
          record.source = url;
        },
        attachMedia: () => undefined,
        stopLoad: () => {
          record.stopped += 1;
        },
        recoverMediaError: () => {
          record.recovered += 1;
        },
        destroy: () => {
          record.destroyed = true;
        },
        on: (_event, listener) => {
          listeners.push(listener);
        },
      };
      return hls;
    },
  };
  return { module, instances, loader: vi.fn(() => Promise.resolve(module)) };
}

const timers: EngineTimers = {
  setInterval: (fn, ms) => setInterval(fn, ms),
  clearInterval: (id) => {
    clearInterval(id);
  },
  now: () => Date.now(),
};

function engine(video: ReturnType<typeof fakeVideo>, hls = fakeHls(), stallSeconds = 10) {
  const failures: MediaFailure[] = [];
  const progress = vi.fn();
  const e = createMediaEngine({ video, loadHls: hls.loader, stallSeconds, onFailure: (f) => failures.push(f), onProgress: progress, timers });
  return { engine: e, failures, progress, hls };
}

describe('hls.js: Lade-Policies', () => {
  it('4xx nie wiederholen, 5xx und Netzfehler wie hls.js', () => {
    expect(retryUnless4xx(null, 0, false, { url: '', code: 401 }, true)).toBe(false);
    expect(retryUnless4xx(null, 0, false, { url: '', code: 429 }, true)).toBe(false);
    expect(retryUnless4xx(null, 0, false, { url: '', code: 503 }, true)).toBe(true);
    expect(retryUnless4xx(null, 0, false, { url: '', code: 500 }, false)).toBe(false);
    expect(retryUnless4xx(null, 0, true, undefined, true)).toBe(true);
  });

  it('hlsConfig setzt Startposition und shouldRetry in alle drei Policies', () => {
    const policy: LoadPolicy = {
      default: { maxTimeToFirstByteMs: 1, maxLoadTimeMs: 2, timeoutRetry: null, errorRetry: { maxNumRetry: 3, retryDelayMs: 1000, maxRetryDelayMs: 8000 } },
    };
    const config = hlsConfig(42, { fragLoadPolicy: policy, playlistLoadPolicy: policy, manifestLoadPolicy: policy });
    expect(config.startPosition).toBe(42);
    for (const p of [config.fragLoadPolicy, config.playlistLoadPolicy, config.manifestLoadPolicy]) {
      expect(p?.default.errorRetry?.shouldRetry).toBe(retryUnless4xx);
      expect(p?.default.errorRetry?.maxNumRetry).toBe(3);
    }
    expect(policy.default.errorRetry?.shouldRetry).toBeUndefined();
  });
});

describe('MediaEngine', () => {
  it('Direct Play: <video src>, Start an der Position nach loadedmetadata, kein hls.js', async () => {
    const video = fakeVideo();
    const { engine: e, hls } = engine(video);
    await e.load({ url: '/api/v1/files/f?st=a', mode: 'directPlay' }, 90);
    expect(video.src).toBe('/api/v1/files/f?st=a');
    expect(hls.loader).not.toHaveBeenCalled();
    video.fire('loadedmetadata');
    expect(video.currentTime).toBe(90);
    expect(video.play).toHaveBeenCalled();
    e.destroy();
    expect(video.count()).toBe(0);
  });

  it('HLS über hls.js: erster fragLoadError mit 429 stoppt das Laden und meldet den Status, weitere zählen nicht', async () => {
    const video = fakeVideo();
    const { engine: e, failures, hls } = engine(video);
    await e.load({ url: '/stream/master.m3u8', mode: 'remux' }, 12);
    const instance = hls.instances[0];
    expect(instance?.source).toBe('/stream/master.m3u8');
    expect(instance?.config.startPosition).toBe(12);
    instance?.emit({ details: 'fragLoadError', fatal: false, response: { code: 429 } });
    instance?.emit({ details: 'fragLoadError', fatal: false, response: { code: 429 } });
    expect(instance?.stopped).toBe(1);
    expect(failures).toEqual([{ cause: 'http', status: 429 }]);
  });

  it('HLS: 5xx nicht fatal → kein Fehler (hls.js wiederholt), fatal ohne Status → media; neue Quelle ersetzt die alte', async () => {
    const video = fakeVideo();
    const { engine: e, failures, hls } = engine(video);
    await e.load({ url: '/a.m3u8', mode: 'transcode' }, 0);
    hls.instances[0]?.emit({ details: 'fragLoadError', fatal: false, response: { code: 503 } });
    expect(failures).toEqual([]);
    hls.instances[0]?.emit({ details: 'bufferAppendError', fatal: true });
    expect(failures).toEqual([{ cause: 'media' }]);
    await e.load({ url: '/a.m3u8', mode: 'transcode' }, 30);
    expect(hls.instances[0]?.destroyed).toBe(true);
    // Fehler der alten Instanz zählen nicht mehr.
    hls.instances[0]?.emit({ details: 'manifestLoadError', fatal: true, response: { code: 401 } });
    expect(failures).toHaveLength(1);
    expect(hls.loader).toHaveBeenCalledTimes(1);
  });

  it('ohne MSE natives HLS, ohne beides unsupported', async () => {
    const native = fakeVideo({ nativeHls: true });
    const first = engine(native, fakeHls(false));
    await first.engine.load({ url: '/n.m3u8', mode: 'remux' }, 0);
    expect(native.src).toBe('/n.m3u8');
    const none = engine(fakeVideo(), fakeHls(false));
    await none.engine.load({ url: '/n.m3u8', mode: 'remux' }, 0);
    expect(none.failures).toEqual([{ cause: 'unsupported' }]);
  });

  it('MediaError → Fehler ohne Status', async () => {
    const video = fakeVideo();
    const { engine: e, failures } = engine(video);
    await e.load({ url: '/f', mode: 'directPlay' }, 0);
    video.fire('error');
    expect(failures).toEqual([{ cause: 'media' }]);
  });

  it('a MEDIA_ERR_DECODE in direct play is reported as decode right away, another MediaError code as media', async () => {
    const video = fakeVideo();
    const { engine: e, failures } = engine(video);
    await e.load({ url: '/f', mode: 'directPlay' }, 0);
    video.error = { code: 3 };
    video.fire('error');
    expect(failures).toEqual([{ cause: 'decode' }]);

    await e.load({ url: '/f', mode: 'directPlay' }, 0);
    video.error = { code: 4 };
    video.fire('error');
    expect(failures).toEqual([{ cause: 'decode' }, { cause: 'media' }]);
  });

  it('hls.js: the first fatal mediaError runs recoverMediaError, the second one is reported as decode; a new source recovers again', async () => {
    const video = fakeVideo();
    const { engine: e, failures, hls } = engine(video);
    await e.load({ url: '/r.m3u8', mode: 'remux' }, 20);
    const first = hls.instances[0];
    first?.emit({ details: 'mediaSourceRequiresReset', type: 'mediaError', fatal: true });
    expect(first?.recovered).toBe(1);
    expect(failures).toEqual([]);
    first?.emit({ details: 'mediaSourceRequiresReset', type: 'mediaError', fatal: true });
    expect(first?.recovered).toBe(1);
    expect(failures).toEqual([{ cause: 'decode' }]);

    await e.load({ url: '/r.m3u8', mode: 'remux' }, 20);
    const second = hls.instances[1];
    second?.emit({ details: 'bufferAppendError', type: 'mediaError', fatal: true });
    expect(failures).toEqual([{ cause: 'decode' }]);
    expect(second?.recovered).toBe(1);
  });

  it('hls.js: a MEDIA_ERR_DECODE of the element shares the one recovery with the fatal mediaError', async () => {
    const video = fakeVideo();
    const { engine: e, failures, hls } = engine(video);
    await e.load({ url: '/r.m3u8', mode: 'remux' }, 0);
    video.error = { code: 3 };
    video.fire('error');
    expect(hls.instances[0]?.recovered).toBe(1);
    expect(failures).toEqual([]);
    hls.instances[0]?.emit({ details: 'mediaSourceRequiresReset', type: 'mediaError', fatal: true });
    expect(failures).toEqual([{ cause: 'decode' }]);
    expect(hls.instances[0]?.recovered).toBe(1);
  });

  it('Stillstands-Wächter: erst nach playing, nach stallSeconds ohne Fortschritt, nicht in der Pause', async () => {
    vi.useFakeTimers();
    const video = fakeVideo();
    const { engine: e, failures, progress } = engine(video, fakeHls(), 10);
    await e.load({ url: '/f', mode: 'directPlay' }, 0);
    // Vor dem ersten `playing` (langsamer Start) kein Stillstand.
    await vi.advanceTimersByTimeAsync(30_000);
    expect(failures).toEqual([]);
    video.fire('playing');
    video.currentTime = 1;
    await vi.advanceTimersByTimeAsync(1000);
    video.currentTime = 2;
    await vi.advanceTimersByTimeAsync(1000);
    expect(progress).toHaveBeenCalled();

    // Pause: die Zeit steht, das ist kein Fehler.
    video.paused = true;
    video.fire('pause');
    await vi.advanceTimersByTimeAsync(60_000);
    expect(failures).toEqual([]);

    // Spielt, aber die Zeit steht: nach 10 s ein Fehler.
    video.paused = false;
    await vi.advanceTimersByTimeAsync(9_000);
    expect(failures).toEqual([]);
    await vi.advanceTimersByTimeAsync(2_000);
    expect(failures).toEqual([{ cause: 'stall' }]);
    e.destroy();
  });
});
