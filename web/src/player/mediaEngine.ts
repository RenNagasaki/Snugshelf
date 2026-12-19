import { hlsConfig, hlsLoadErrors, sessionCheckStatuses, type HlsLike, type HlsLoader, type HlsModule } from './hls';

/** Was die Engine vom `<video>` braucht (in Vitest eine Fälschung). */
export interface MediaElementLike {
  src: string;
  currentTime: number;
  readonly paused: boolean;
  readonly ended: boolean;
  /** `MediaError` of the element (`code` 3 = `MEDIA_ERR_DECODE`). */
  readonly error?: { readonly code: number } | null;
  play(): Promise<void>;
  load(): void;
  removeAttribute(name: string): void;
  canPlayType(type: string): string;
  addEventListener(type: string, listener: () => void): void;
  removeEventListener(type: string, listener: () => void): void;
}

export type PlaybackMode = 'directPlay' | 'remux' | 'transcode' | 'live';

export interface MediaSourceSpec {
  /** Absolute oder zur Seite relative URL (`baseUrl` + `streamUrl` aus `decide`). */
  readonly url: string;
  readonly mode: PlaybackMode;
}

/**
 * Ein Abspielfehler: `status` nur, wenn der Player ihn sieht (hls.js), sonst `undefined` (`MediaError`, Stillstand).
 * `decode`: the browser could not decode the stream (`MEDIA_ERR_DECODE`, or a fatal hls.js media error after one
 * `recoverMediaError`); the machine may ask for a transcode (D157 (10)).
 */
export interface MediaFailure {
  readonly status?: number;
  readonly cause: 'http' | 'media' | 'decode' | 'stall' | 'unsupported';
}

export interface EngineTimers {
  setInterval(handler: () => void, ms: number): number;
  clearInterval(id: number): void;
  now(): number;
}

export interface MediaEngineOptions {
  readonly video: MediaElementLike;
  readonly loadHls: HlsLoader;
  /** `stallSeconds` aus `/system/info` (Stillstands-Wächter, ARCHITECTURE §7). */
  readonly stallSeconds: number;
  readonly onFailure: (failure: MediaFailure) => void;
  /** `currentTime` ist weitergelaufen (setzt Zähler des Ablaufs zurück). */
  readonly onProgress?: () => void;
  readonly timers?: EngineTimers;
}

export interface MediaEngine {
  /** Neue Quelle ab `startSeconds`. `autoplay` false lässt das Video pausiert (Retry in der Pause). */
  load(source: MediaSourceSpec, startSeconds: number, autoplay?: boolean): Promise<void>;
  readonly source: () => MediaSourceSpec | undefined;
  destroy(): void;
}

const defaultTimers: EngineTimers = {
  setInterval: (handler, ms) => window.setInterval(handler, ms),
  clearInterval: (id) => {
    window.clearInterval(id);
  },
  now: () => Date.now(),
};

const hlsMime = 'application/vnd.apple.mpegurl';

/** `MediaError.MEDIA_ERR_DECODE`. */
const mediaErrDecode = 3;

/**
 * Spielt eine Entscheidung von `decide` ab (PLAYBACK „Sieht der Player den HTTP-Status?“): Direct Play über `<video src>`,
 * Remux/Transcode über hls.js, wo `ManagedMediaSource`/`MediaSource` da ist (auch Safari/iOS), natives HLS nur ohne MSE.
 * Meldet den ersten Lade-Fehler mit 401/403/404/429 (`hls.stopLoad()`), jeden `MediaError`, jeden fatalen hls.js-Fehler
 * und den Stillstand (nicht pausiert, `currentTime` steht seit `stallSeconds`). A decode error (`MEDIA_ERR_DECODE` or a
 * fatal hls.js `mediaError`) is reported as `decode`; with hls.js only after one `recoverMediaError` per source failed.
 * Der Wächter läuft erst nach dem ersten
 * `playing`, damit ein langsamer Start (Transcode) nicht als Stillstand gilt; WebKit meldet einen 401 beim Start als
 * `MediaError` (Code 4).
 */
export function createMediaEngine(options: MediaEngineOptions): MediaEngine {
  const { video } = options;
  const timers = options.timers ?? defaultTimers;
  let hlsModule: HlsModule | undefined;
  let hls: HlsLike | undefined;
  let current: MediaSourceSpec | undefined;
  let generation = 0;
  let failed = false;
  let recovered = false;
  let armed = false;
  let lastTime = -1;
  let lastChange = timers.now();

  const fail = (failure: MediaFailure, gen: number) => {
    if (gen !== generation || failed) return;
    failed = true;
    options.onFailure(failure);
  };

  const decodeFailed = (gen: number) => {
    if (gen !== generation || failed) return;
    if (hls !== undefined && !recovered) {
      recovered = true;
      hls.recoverMediaError();
      return;
    }
    fail({ cause: 'decode' }, gen);
  };

  const onError = () => {
    if (video.error?.code === mediaErrDecode) decodeFailed(generation);
    else fail({ cause: 'media' }, generation);
  };
  const onPlaying = () => {
    armed = true;
    lastTime = video.currentTime;
    lastChange = timers.now();
  };
  const onPause = () => {
    lastChange = timers.now();
  };
  video.addEventListener('error', onError);
  video.addEventListener('playing', onPlaying);
  video.addEventListener('pause', onPause);

  const watcher = timers.setInterval(() => {
    const now = timers.now();
    if (video.paused || video.ended) {
      lastChange = now;
      return;
    }
    if (video.currentTime !== lastTime) {
      if (lastTime >= 0) options.onProgress?.();
      lastTime = video.currentTime;
      lastChange = now;
      return;
    }
    if (armed && now - lastChange >= options.stallSeconds * 1000) fail({ cause: 'stall' }, generation);
  }, 1000);

  const detach = () => {
    hls?.destroy();
    hls = undefined;
  };

  const startDirect = (url: string, startSeconds: number) => {
    const seek = () => {
      video.removeEventListener('loadedmetadata', seek);
      if (startSeconds > 0) video.currentTime = startSeconds;
    };
    video.addEventListener('loadedmetadata', seek);
    video.src = url;
    video.load();
  };

  const startHls = (module: HlsModule, url: string, startSeconds: number, gen: number) => {
    const instance = module.create(hlsConfig(startSeconds, module.defaults));
    hls = instance;
    instance.on('hlsError', (_event, data) => {
      if (gen !== generation || failed) return;
      const status = data.response?.code;
      if (hlsLoadErrors.has(data.details) && status !== undefined && sessionCheckStatuses.has(status)) {
        instance.stopLoad();
        fail({ cause: 'http', status }, gen);
        return;
      }
      if (!data.fatal) return;
      if (status !== undefined && status !== 0) fail({ cause: 'http', status }, gen);
      else if (data.type === 'mediaError') decodeFailed(gen);
      else fail({ cause: 'media' }, gen);
    });
    instance.attachMedia(video as unknown as HTMLMediaElement);
    instance.loadSource(url);
  };

  return {
    source: () => current,
    async load(source, startSeconds, autoplay = true) {
      generation += 1;
      const gen = generation;
      failed = false;
      recovered = false;
      armed = false;
      lastTime = -1;
      lastChange = timers.now();
      current = source;
      detach();
      if (source.mode === 'directPlay') {
        startDirect(source.url, startSeconds);
      } else {
        hlsModule ??= await options.loadHls().catch(() => undefined);
        if (gen !== generation) return;
        if (hlsModule?.isSupported() === true) startHls(hlsModule, source.url, startSeconds, gen);
        else if (video.canPlayType(hlsMime) !== '') startDirect(source.url, startSeconds);
        else {
          fail({ cause: 'unsupported' }, gen);
          return;
        }
      }
      if (autoplay) {
        // Autoplay kann der Browser verweigern (ohne Geste), dann startet der User über die Bedienelemente.
        try {
          await video.play();
        } catch {
          // bleibt pausiert
        }
      }
    },
    destroy() {
      generation += 1;
      timers.clearInterval(watcher);
      video.removeEventListener('error', onError);
      video.removeEventListener('playing', onPlaying);
      video.removeEventListener('pause', onPause);
      detach();
      video.removeAttribute('src');
      video.load();
    },
  };
}
