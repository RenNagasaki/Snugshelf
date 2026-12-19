import type { ErrorData, HlsConfig, LoaderResponse, LoadPolicy, RetryConfig } from 'hls.js';

/**
 * Was der Player von hls.js braucht (M3 Welle 2, `m3-player-web`). Über diese Schnittstelle bekommt Vitest eine Fälschung
 * (jsdom hat kein `MediaSource`), der Browser lädt hls.js per `import()` nur auf `/play/$id` (Review N-3).
 */
export interface HlsLike {
  loadSource(url: string): void;
  attachMedia(media: HTMLMediaElement): void;
  stopLoad(): void;
  /** Detach and re-attach the media element (new `MediaSource`), the documented recovery after a fatal media error. */
  recoverMediaError(): void;
  destroy(): void;
  on(event: 'hlsError', listener: (event: 'hlsError', data: HlsErrorData) => void): void;
}

/** Teil von `ErrorData`, den der Ablauf nach einem Abspielfehler auswertet. */
export interface HlsErrorData {
  /** `ErrorDetails` von hls.js als Text (z. B. `fragLoadError`). */
  readonly details: ErrorData['details'] | string;
  /** `ErrorTypes` of hls.js as text (`networkError`, `mediaError`, ...). */
  readonly type?: ErrorData['type'] | string;
  readonly fatal: boolean;
  readonly response?: Pick<LoaderResponse, 'code'> | undefined;
}

export interface HlsModule {
  /** `Hls.isSupported()`: `ManagedMediaSource` oder `MediaSource` vorhanden (auch Safari/iOS ab 17.1). */
  isSupported(): boolean;
  create(config: Partial<HlsConfig>): HlsLike;
  /** Standard-Lade-Policies (`Hls.DefaultConfig`), die `hlsConfig` um `retryUnless4xx` ergänzt. */
  readonly defaults?: HlsPolicies;
}

export type HlsPolicies = Partial<Pick<HlsConfig, 'fragLoadPolicy' | 'playlistLoadPolicy' | 'manifestLoadPolicy'>>;

export type HlsLoader = () => Promise<HlsModule>;

/** Lädt hls.js erst bei Bedarf (eigener Chunk, nur die Seite des Players). */
export const loadHls: HlsLoader = async () => {
  const { default: Hls } = await import('hls.js');
  return {
    isSupported: () => Hls.isSupported(),
    create: (config) => new Hls(config) as unknown as HlsLike,
    defaults: {
      fragLoadPolicy: Hls.DefaultConfig.fragLoadPolicy,
      playlistLoadPolicy: Hls.DefaultConfig.playlistLoadPolicy,
      manifestLoadPolicy: Hls.DefaultConfig.manifestLoadPolicy,
    },
  };
};

/** Lade-Fehler von hls.js, deren HTTP-Status der Ablauf D35 auswertet (PLAYBACK „Sieht der Player den HTTP-Status?“ Folge 1). */
export const hlsLoadErrors: ReadonlySet<string> = new Set(['fragLoadError', 'levelLoadError', 'manifestLoadError']);

/** Status, nach denen der Player sofort `GET /sessions/{id}` fragt (ARCHITECTURE §7). */
export const sessionCheckStatuses: ReadonlySet<number> = new Set([401, 403, 404, 429]);

/**
 * `shouldRetry` der Lade-Policies: 4xx nie wiederholen (sonst drei sinnlose Requests in 7 s), 5xx und Netzfehler wie
 * hls.js es ohnehin entscheidet (`retry`).
 */
export function retryUnless4xx(_config: RetryConfig | null | undefined, _count: number, _timeout: boolean, response: LoaderResponse | undefined, retry: boolean): boolean {
  const code = response?.code;
  if (code !== undefined && code >= 400 && code < 500) return false;
  return retry;
}

function withRetryRule(policy: LoadPolicy | undefined): LoadPolicy | undefined {
  if (policy === undefined) return undefined;
  const rule = (retry: RetryConfig | null) => (retry === null ? null : { ...retry, shouldRetry: retryUnless4xx });
  return { default: { ...policy.default, errorRetry: rule(policy.default.errorRetry) } };
}

/**
 * Konfiguration je Quelle: Startposition in Sekunden und die Lade-Policies mit `retryUnless4xx`. `defaults` sind die
 * Standard-Policies von hls.js (`Hls.DefaultConfig`), im Test leer.
 */
export function hlsConfig(startSeconds: number, defaults: HlsPolicies = {}): Partial<HlsConfig> {
  const config: Partial<HlsConfig> = { startPosition: startSeconds };
  const frag = withRetryRule(defaults.fragLoadPolicy);
  const playlist = withRetryRule(defaults.playlistLoadPolicy);
  const manifest = withRetryRule(defaults.manifestLoadPolicy);
  if (frag !== undefined) config.fragLoadPolicy = frag;
  if (playlist !== undefined) config.playlistLoadPolicy = playlist;
  if (manifest !== undefined) config.manifestLoadPolicy = manifest;
  return config;
}

/** One fragment of a loaded live playlist: start on the media timeline in seconds, program date-time in ms. */
export interface LiveFragment {
  readonly start: number;
  readonly duration: number;
  readonly programDateTime: number | null;
}

export interface LiveLevelDetails {
  readonly fragments: readonly LiveFragment[];
}

/** What the live HLS engine of a channel (`livetv-player/liveHls.ts`, M6 `m6-livehls`) needs from hls.js. */
export interface LiveHlsLike {
  loadSource(url: string): void;
  attachMedia(media: HTMLMediaElement): void;
  startLoad(startPosition: number): void;
  stopLoad(): void;
  destroy(): void;
  /** Program date-time of the frame on screen. */
  readonly playingDate: Date | null;
  on(event: 'hlsError', listener: (event: 'hlsError', data: HlsErrorData) => void): void;
  on(event: 'hlsLevelLoaded', listener: (event: 'hlsLevelLoaded', data: { readonly details: LiveLevelDetails }) => void): void;
  /** A live reload merged into the level; the details hold the current window with aligned fragment starts. */
  on(event: 'hlsLevelUpdated', listener: (event: 'hlsLevelUpdated', data: { readonly details: LiveLevelDetails }) => void): void;
  /** The media source is open on the element (asynchronous after `attachMedia`, slower in WebKit on a reused element). */
  on(event: 'hlsMediaAttached', listener: (event: 'hlsMediaAttached') => void): void;
}

export interface LiveHlsModule {
  isSupported(): boolean;
  create(config: Partial<HlsConfig>): LiveHlsLike;
  readonly defaults?: HlsPolicies;
}

export type LiveHlsLoader = () => Promise<LiveHlsModule>;

/** The same lazy hls.js chunk as `loadHls`, typed for live playback. */
export const loadLiveHls: LiveHlsLoader = async () => {
  const module = await loadHls();
  return {
    isSupported: () => module.isSupported(),
    create: (config) => module.create(config) as unknown as LiveHlsLike,
    ...(module.defaults === undefined ? {} : { defaults: module.defaults }),
  };
};

export interface LiveHlsTiming {
  /** Live edge minus the planned time: how far the server encodes ahead. */
  readonly aheadSeconds: number;
}

/**
 * Live config (LIVE_TV S1): the engine starts loading itself at the planned position (`startLoad`) and hls.js keeps
 * that distance to the live edge. No latency catch-up: a young run's window is short and its edge runs up to a segment
 * past the sync point, so any finite max latency jumped the playhead one segment ahead (WebKit E2E, 2026-12-04).
 */
export function liveHlsConfig(timing: LiveHlsTiming, defaults: HlsPolicies = {}): Partial<HlsConfig> {
  const policies = hlsConfig(0, defaults);
  delete policies.startPosition;
  const liveSyncDuration = Math.max(0, timing.aheadSeconds);
  return {
    ...policies,
    autoStartLoad: false,
    liveSyncDuration,
    liveMaxLatencyDuration: Number.POSITIVE_INFINITY,
    // Starts at the fragment holding the start position without a seek; the engine's correction seek covers the rest.
    startOnSegmentBoundary: true,
  };
}
