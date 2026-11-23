import type { ErrorData, HlsConfig, LoaderResponse, LoadPolicy, RetryConfig } from 'hls.js';

/**
 * Was der Player von hls.js braucht (M3 Welle 2, `m3-player-web`). Über diese Schnittstelle bekommt Vitest eine Fälschung
 * (jsdom hat kein `MediaSource`), der Browser lädt hls.js per `import()` nur auf `/play/$id` (Review N-3).
 */
export interface HlsLike {
  loadSource(url: string): void;
  attachMedia(media: HTMLMediaElement): void;
  stopLoad(): void;
  destroy(): void;
  on(event: 'hlsError', listener: (event: 'hlsError', data: HlsErrorData) => void): void;
}

/** Teil von `ErrorData`, den der Ablauf nach einem Abspielfehler auswertet. */
export interface HlsErrorData {
  /** `ErrorDetails` von hls.js als Text (z. B. `fragLoadError`). */
  readonly details: ErrorData['details'] | string;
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
