import type { components } from '../api/schema.gen';
import { ticksPerSecond } from '../ui/format';

/** Antwort auf einen Progress (`GET /sessions/{id}` hat dieselbe Form). */
export type SessionView = components['schemas']['SessionView'];

export function secondsToTicks(seconds: number): number {
  return Math.max(0, Math.round(seconds * ticksPerSecond));
}

/** Takt der Meldungen (PLAYBACK „Fortschritt“, Spike: 10 s auch im Pausenzustand). */
export const progressIntervalMs = 10_000;

/** Woher die Position kommt, in der WebUI das `<video>` (`m3-player-web`). */
export interface ProgressSource {
  readonly positionTicks: () => number;
  readonly paused: () => boolean;
}

/** Anlass einer Meldung, nur für Aufrufer und Tests (der Server bekommt ihn nicht). */
export type ProgressReason = 'interval' | 'hidden' | 'visible' | 'pagehide' | 'manual';

export interface ProgressReporterOptions {
  /** `AuthSession.fetch` (hängt das Token an). */
  readonly fetch: (request: Request) => Promise<Response>;
  /** Pfad-Präfix aus `Http:BaseUrl` ("" oder "/a/b"). */
  readonly baseUrl: string;
  readonly sessionId: string;
  readonly source: ProgressSource;
  /** Jede Antwort mit Inhalt (Zustand der Session, z. B. `ended`). */
  readonly onSession?: (session: SessionView, reason: ProgressReason) => void;
  /** Antwort ohne Erfolg (`Response`) oder Netzfehler (geworfen). Der Aufrufer entscheidet (D35: erst `GET /sessions/{id}`). */
  readonly onError?: (error: unknown, reason: ProgressReason) => void;
  readonly intervalMs?: number;
  /** In Tests ersetzbar, sonst `document` und `window`. */
  readonly document?: ProgressDocument;
  readonly window?: ProgressWindow;
}

/** Was der Reporter von `document` braucht. */
export interface ProgressDocument {
  readonly visibilityState: DocumentVisibilityState;
  addEventListener(type: 'visibilitychange', listener: () => void): void;
  removeEventListener(type: 'visibilitychange', listener: () => void): void;
}

/** Was der Reporter von `window` braucht. */
export interface ProgressWindow {
  addEventListener(type: 'pagehide', listener: () => void): void;
  removeEventListener(type: 'pagehide', listener: () => void): void;
  setInterval(handler: () => void, timeout: number): number;
  clearInterval(id: number): void;
}

export interface ProgressReporter {
  /** Sofort melden, z. B. bei Pause, Seek und vor dem Stopp (`DELETE /sessions/{id}`). */
  readonly report: (reason?: ProgressReason) => Promise<void>;
  readonly stop: () => void;
}

/**
 * Einzige Stelle für `POST /sessions/{id}/progress` in der WebUI (ROADMAP M3 0c, Review M-6), für `m3-player-web` und
 * `m3-progress`: Takt 10 s, dazu bei `visibilitychange` → `hidden`, beim Wiedersichtbarwerden und bei `pagehide` mit
 * `keepalive` (PLAYBACK „Spikes M3“ Folge 3). Bei `pagehide` lässt sich ein abgelaufenes Access-Token nicht mehr
 * erneuern, dann geht die letzte Meldung verloren (Review N-5, hingenommen).
 */
export function startProgressReporter(options: ProgressReporterOptions): ProgressReporter {
  const doc = options.document ?? document;
  const win = options.window ?? window;
  const url = `${options.baseUrl}/api/v1/sessions/${encodeURIComponent(options.sessionId)}/progress`;
  let stopped = false;

  const report = async (reason: ProgressReason = 'manual'): Promise<void> => {
    if (stopped) return;
    const body = JSON.stringify({ positionTicks: options.source.positionTicks(), paused: options.source.paused() });
    try {
      const request = new Request(url, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body,
        keepalive: reason === 'pagehide',
      });
      const response = await options.fetch(request);
      if (!response.ok) {
        options.onError?.(response, reason);
        return;
      }
      if (options.onSession !== undefined) options.onSession((await response.json()) as SessionView, reason);
    } catch (error) {
      options.onError?.(error, reason);
    }
  };

  const onVisibility = () => {
    void report(doc.visibilityState === 'hidden' ? 'hidden' : 'visible');
  };
  const onPageHide = () => {
    void report('pagehide');
  };
  const timer = win.setInterval(() => {
    void report('interval');
  }, options.intervalMs ?? progressIntervalMs);
  doc.addEventListener('visibilitychange', onVisibility);
  win.addEventListener('pagehide', onPageHide);

  return {
    report,
    stop: () => {
      if (stopped) return;
      stopped = true;
      win.clearInterval(timer);
      doc.removeEventListener('visibilitychange', onVisibility);
      win.removeEventListener('pagehide', onPageHide);
    },
  };
}
