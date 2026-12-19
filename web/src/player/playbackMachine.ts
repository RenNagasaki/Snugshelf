import { ApiError } from '../api/problem';
import type { components } from '../api/schema.gen';
import type { MediaFailure } from './mediaEngine';
import type { ProgressReporter, SessionView } from './progress';

export type DecideResponse = components['schemas']['DecideResponse'];
export type SessionEndReason = NonNullable<components['schemas']['SessionEndReason']>;
export type PlaybackFallback = NonNullable<components['schemas']['PlaybackFallback']>;

/** Was der Automat an `decide` übergibt (Profil, Item und UI-Sprache setzt der Aufrufer dazu). */
export interface DecideInput {
  readonly sessionId?: string;
  readonly positionTicks?: number;
  readonly audioStreamId?: string;
  readonly subtitleStreamId?: string;
  readonly subtitleOff?: boolean;
  /** Höchste Auflösung nur für diese Wiedergabe (`MaxQualities`, `deviceProfile.maxResolution`), fehlt = Original. */
  readonly maxResolution?: string;
  /** Forced transcode of the running session after a decode error (D157 (10)), only with `sessionId`. */
  readonly fallback?: PlaybackFallback;
}

/** Meldungen an den User (Texte `player.messages.<name>`). */
export type PlayerMessage = 'replaced' | 'stopped' | 'limit' | 'transcodeSpace' | 'unavailable' | 'unsupported';

export type PlayerView =
  | { readonly kind: 'starting' }
  | { readonly kind: 'playing'; readonly decision: DecideResponse }
  | { readonly kind: 'recovering'; readonly decision: DecideResponse | undefined }
  | { readonly kind: 'waiting'; readonly delayMs: number }
  | { readonly kind: 'message'; readonly message: PlayerMessage; readonly canRetry: boolean }
  | { readonly kind: 'signIn' }
  | { readonly kind: 'failed'; readonly error: unknown };

export interface MachineTimers {
  setTimeout(handler: () => void, ms: number): number;
  clearTimeout(id: number): void;
}

export interface PlaybackMachineDeps {
  readonly decide: (input: DecideInput) => Promise<DecideResponse>;
  /** `GET /sessions/{id}`: `null` bei 404, wirft bei Netzfehler oder 5xx. */
  readonly getSession: (id: string) => Promise<SessionView | null>;
  /** `DELETE /sessions/{id}` (Fehler egal). */
  readonly stopSession: (id: string) => Promise<void>;
  /** Quelle laden (`baseUrl` + `streamUrl`) ab Position in Ticks, auch für den Retry mit derselben URL. */
  readonly load: (decision: DecideResponse, startTicks: number) => Promise<void> | void;
  /** Aktuelle Position des `<video>` in Ticks. */
  readonly position: () => number;
  /** Startet den Progress-Reporter für eine Session (`progress.ts`). */
  readonly startReporter: (sessionId: string, handlers: ReporterHandlers) => ProgressReporter;
  readonly onView: (view: PlayerView) => void;
  readonly timers?: MachineTimers;
}

export interface ReporterHandlers {
  readonly onSession: (session: SessionView) => void;
  readonly onError: (error: unknown) => void;
}

/** Backoff, wenn `GET /sessions/{id}` scheitert oder auch frische URLs nicht helfen: 1, 2, 4 … bis 60 s. */
export function backoffMs(attempt: number): number {
  return Math.min(60_000, 1000 * 2 ** Math.max(0, attempt));
}

const defaultTimers: MachineTimers = {
  setTimeout: (handler, ms) => window.setTimeout(handler, ms),
  clearTimeout: (id) => {
    window.clearTimeout(id);
  },
};

function isApiError(error: unknown, code: string): boolean {
  return error instanceof ApiError && error.problem.code === code;
}

/** Fehler von `decide`, für die es eine eigene Meldung gibt (sonst `failed` mit `ErrorText`). */
function decideMessage(error: unknown): PlayerMessage | undefined {
  if (isApiError(error, 'playback.limit_reached')) return 'limit';
  if (isApiError(error, 'playback.transcode_space')) return 'transcodeSpace';
  if (isApiError(error, 'playback.version_not_found') || isApiError(error, 'playback.not_playable')) return 'unavailable';
  return undefined;
}

/**
 * Ablauf nach einem Abspielfehler (ARCHITECTURE §7, D35, Review H-4, N-7) als Automat ohne DOM. Auslöser: der erste
 * hls.js-Lade-Fehler mit 401/403/404/429, jeder `MediaError`, der Stillstands-Wächter (`MediaEngine`), ein abgelehnter
 * Progress und das SSE-Event `session` mit `ended` für die eigene Session. Dann `GET /sessions/{id}`:
 * - `active` (auch `dormant` ohne `blockedBy`): einmal dieselbe URL ab der letzten Position, scheitert das, `decide` mit
 *   `sessionId` (frische URLs), danach Backoff bis 60 s und erneut. Ein 404 auf Medien (Version zum Grabstein, D81 N-4)
 *   geht gleich zu `decide` mit `sessionId` (ohne `mediaVersionId`, der Server wählt), scheitert das: „nicht mehr verfügbar“.
 * - `dormant` mit `blockedBy=limit`/`transcode_space`: Meldung, erneut erst nach einer Aktion des Users (`retry`).
 * - `ended`: `timeout` → `decide` mit der letzten Position (neue Session), `replaced` und `advanced` → Meldung ohne Neustart,
 *   `stopped` (auch Admin-Stopp) → Meldung, `revoked` → zur Anmeldung. 404 der Session wie `timeout`.
 * - `GET` scheitert selbst (Netz, Server weg) → Backoff bis 60 s, dann erneut `GET`.
 * Während ein Fehler läuft, zählen weitere nicht (WebKit stellt Tausende Requests je Sekunde).
 * Decode error (`cause: 'decode'`, D157 (10)): in remux or direct play and the first time per session the flow above is
 * skipped; `decide` with `sessionId`, the position and `fallback: 'decodeError'` continues the session as a transcode at that
 * position. A 429 shows the limit or space message and its retry sends the fallback again. In transcode or a second time
 * per session a decode error runs the flow above like `media`.
 */
export class PlaybackMachine {
  private readonly timers: MachineTimers;
  private decision: DecideResponse | undefined;
  private reporter: ProgressReporter | undefined;
  private view: PlayerView = { kind: 'starting' };
  private busy = false;
  private retriedSameUrl = false;
  private refreshedUrls = false;
  private attempt = 0;
  private timer: number | undefined;
  private left = false;
  private lastPosition = 0;
  private maxResolution: string | undefined;
  private pendingChanges = 0;
  private deferredFailure: MediaFailure | undefined;
  /** Session that already sent its decode-error fallback (once per session). */
  private fallbackSessionId: string | undefined;
  /** The fallback was refused with a limit message; `retry` sends it again. */
  private fallbackPending = false;

  constructor(private readonly deps: PlaybackMachineDeps) {
    this.timers = deps.timers ?? defaultTimers;
  }

  /** Nach einem `await` neu lesen (`leave` kann inzwischen gelaufen sein). */
  private isLeft(): boolean {
    return this.left;
  }

  get current(): PlayerView {
    return this.view;
  }

  get sessionId(): string | undefined {
    return this.decision?.sessionId;
  }

  /** Erster Start (Fortsetzen ab `positionTicks`, z. B. `userState.positionTicks`). */
  async start(positionTicks?: number): Promise<void> {
    this.setView({ kind: 'starting' });
    await this.begin(positionTicks === undefined || positionTicks <= 0 ? {} : { positionTicks });
  }

  /** Die Wiedergabe läuft (Zeit ist weitergelaufen): Zähler für Retry und Backoff zurück. */
  progressed(): void {
    if (this.busy || this.left) return;
    this.retriedSameUrl = false;
    this.refreshedUrls = false;
    this.attempt = 0;
  }

  /** Abspielfehler aus der Engine. */
  fail(failure: MediaFailure): void {
    if (this.busy || this.left || this.decision === undefined) return;
    if (this.pendingChanges > 0) {
      // Requests on the old URL get 404 once the server has the new decision; the outcome of the change decides.
      this.deferredFailure ??= failure;
      return;
    }
    if (failure.cause === 'unsupported') {
      this.setView({ kind: 'message', message: 'unsupported', canRetry: false });
      return;
    }
    if (this.view.kind !== 'playing') return;
    this.busy = true;
    this.lastPosition = this.deps.position();
    if (failure.cause === 'decode' && this.canFallback(this.decision)) {
      void this.fallback();
      return;
    }
    void this.recover(failure.status === 404);
  }

  /** SSE `session` mit `ended` oder ein Progress, der `ended` meldet (nur für die eigene Session). */
  ended(sessionId: string, reason: SessionEndReason | null | undefined): void {
    if (this.left || sessionId !== this.decision?.sessionId) return;
    // Timeout: erst beim nächsten Abspielen neu (Pause), das erledigt der Ablauf nach dem Fehler.
    if (reason === 'timeout' || reason === null || reason === undefined) return;
    this.cancelTimer();
    this.busy = false;
    void this.onEnded(reason);
  }

  /** Erneut versuchen nach einer Meldung (Limit, Platz) auf Aktion des Users. */
  async retry(): Promise<void> {
    if (this.left) return;
    this.cancelTimer();
    this.busy = false;
    this.retriedSameUrl = false;
    this.refreshedUrls = false;
    this.attempt = 0;
    if (this.decision === undefined) {
      await this.start(this.lastPosition);
      return;
    }
    this.busy = true;
    if (this.fallbackPending) {
      await this.fallback();
      return;
    }
    await this.recover(false);
  }

  /** Spurwechsel: `decide` mit `sessionId`, Spur und aktueller Position. Fehler gehen an den Aufrufer, die Wiedergabe läuft weiter. */
  async changeTracks(change: Pick<DecideInput, 'audioStreamId' | 'subtitleStreamId' | 'subtitleOff'>): Promise<void> {
    await this.redecide(change);
  }

  /**
   * Qualitätswahl im Player: `decide` mit `sessionId`, aktueller Position und `maxResolution` (`null` = Original). Gilt
   * für diese Wiedergabe, auch für spätere `decide` im Ablauf D35. Scheitert `decide`, bleibt die alte Qualität.
   */
  async changeQuality(maxResolution: string | null): Promise<void> {
    if (this.decision === undefined || this.left) return;
    const previous = this.maxResolution;
    this.maxResolution = maxResolution ?? undefined;
    try {
      await this.redecide({});
    } catch (error) {
      this.maxResolution = previous;
      throw error;
    }
  }

  /**
   * The audio output changed (D155): `decide` with `sessionId` and the current position, so the device profile carries
   * the channels of the new output. Fails to the caller; playback keeps the old stream then.
   */
  async changeOutput(): Promise<void> {
    if (this.decision === undefined || this.left) return;
    await this.redecide({});
  }

  get quality(): string | null {
    return this.maxResolution ?? null;
  }

  /**
   * `decide` with `sessionId` and the current position; reloads only when `streamUrl` or the mode differ (the server
   * changes the URL on every stream-relevant change). While the change is pending no failure starts the flow D35; a held
   * back failure counts only when the old URL keeps playing (`decide` fails or returns the same URL).
   */
  private async redecide(change: DecideInput): Promise<void> {
    const decision = this.decision;
    if (decision === undefined || this.left) return;
    const position = this.deps.position();
    this.pendingChanges += 1;
    let next: DecideResponse;
    try {
      next = await this.decide({ sessionId: decision.sessionId, positionTicks: position, ...change });
    } catch (error) {
      this.finishChange(false);
      throw error;
    }
    if (this.isLeft()) return;
    if (next.streamUrl === decision.streamUrl && next.mode === decision.mode) {
      await this.adopt(next, position, false);
      this.finishChange(false);
      return;
    }
    // Finished before `load`: the engine reports only the first failure per source, a swallowed one would stop the flow.
    this.finishChange(true);
    await this.adopt(next, position);
  }

  private finishChange(reloading: boolean): void {
    this.pendingChanges -= 1;
    if (reloading) this.deferredFailure = undefined;
    if (this.pendingChanges > 0) return;
    const deferred = this.deferredFailure;
    this.deferredFailure = undefined;
    if (deferred !== undefined) this.fail(deferred);
  }

  private decide(input: DecideInput): Promise<DecideResponse> {
    return this.deps.decide(this.maxResolution === undefined ? input : { ...input, maxResolution: this.maxResolution });
  }

  /** Seite verlassen: letzter Progress, dann `DELETE /sessions/{id}` (D35, CON-2). */
  async leave(): Promise<void> {
    if (this.left) return;
    this.left = true;
    this.cancelTimer();
    const reporter = this.reporter;
    this.reporter = undefined;
    const id = this.decision?.sessionId;
    if (reporter !== undefined) {
      await reporter.report('manual');
      reporter.stop();
    }
    if (id !== undefined) await this.deps.stopSession(id).catch(() => undefined);
  }

  /** Pause oder Seek: sofort melden (PLAYBACK „Fortschritt“). */
  report(): void {
    void this.reporter?.report('manual');
  }

  private async begin(input: DecideInput): Promise<void> {
    this.fallbackPending = false;
    try {
      const decision = await this.decide(input);
      if (this.left) return;
      await this.adopt(decision, Number(decision.startPositionTicks));
    } catch (error) {
      if (this.left) return;
      this.busy = false;
      const message = decideMessage(error);
      this.setView(message === undefined ? { kind: 'failed', error } : { kind: 'message', message, canRetry: message !== 'unavailable' });
    }
  }

  private async adopt(decision: DecideResponse, startTicks: number, reload = true): Promise<void> {
    const previous = this.decision;
    this.decision = decision;
    if (previous?.sessionId !== decision.sessionId) this.restartReporter(decision.sessionId);
    this.busy = false;
    this.setView({ kind: 'playing', decision });
    if (reload) await this.deps.load(decision, startTicks);
  }

  private restartReporter(sessionId: string): void {
    this.reporter?.stop();
    this.reporter = this.deps.startReporter(sessionId, {
      onSession: (session) => {
        if (session.state === 'ended') this.ended(session.id, session.endReason);
      },
      onError: (error) => {
        // Abgelehnter Progress (401/403/404): wie ein Abspielfehler ohne Status. Netzfehler sieht der Wächter.
        if (error instanceof Response && [401, 403, 404].includes(error.status)) this.fail({ cause: 'http' });
      },
    });
  }

  private async recover(mediaGone: boolean): Promise<void> {
    const decision = this.decision;
    if (decision === undefined) return;
    this.setView({ kind: 'recovering', decision });
    let session: SessionView | null;
    try {
      session = await this.deps.getSession(decision.sessionId);
    } catch {
      this.wait(() => {
        void this.recover(mediaGone);
      });
      return;
    }
    // Inzwischen beendet (SSE) oder verlassen: nichts mehr tun.
    if (this.left || this.view.kind !== 'recovering') return;
    if (session === null) {
      await this.restartNew();
      return;
    }
    if (session.state === 'ended') {
      await this.onEnded(session.endReason ?? 'stopped');
      return;
    }
    if (session.state === 'dormant' && session.blockedBy === 'limit') {
      this.halt('limit');
      return;
    }
    if (session.state === 'dormant' && session.blockedBy === 'transcode_space') {
      this.halt('transcodeSpace');
      return;
    }
    // active oder dormant ohne blockedBy (N-7): fortsetzen.
    if (mediaGone) {
      await this.refresh(decision, true);
      return;
    }
    if (!this.retriedSameUrl) {
      this.retriedSameUrl = true;
      this.busy = false;
      this.setView({ kind: 'playing', decision });
      await this.deps.load(decision, this.lastPosition);
      return;
    }
    if (!this.refreshedUrls) {
      this.refreshedUrls = true;
      await this.refresh(decision, false);
      return;
    }
    this.wait(() => {
      this.refreshedUrls = false;
      void this.recover(false);
    });
  }

  private canFallback(decision: DecideResponse): boolean {
    return (decision.mode === 'remux' || decision.mode === 'directPlay') && this.fallbackSessionId !== decision.sessionId;
  }

  /** Decode error: `decide` with `sessionId`, the last position and `fallback`, then load the transcode there (D157 (10)). */
  private async fallback(): Promise<void> {
    const decision = this.decision;
    if (decision === undefined) return;
    this.fallbackSessionId = decision.sessionId;
    this.fallbackPending = true;
    this.setView({ kind: 'recovering', decision });
    let next: DecideResponse;
    try {
      next = await this.decide({ sessionId: decision.sessionId, positionTicks: this.lastPosition, fallback: 'decodeError' });
    } catch (error) {
      if (this.left) return;
      const message = decideMessage(error);
      if (message === 'limit' || message === 'transcodeSpace') {
        this.halt(message);
        return;
      }
      this.fallbackPending = false;
      if (message === 'unavailable') {
        this.halt(message);
        return;
      }
      await this.recover(false);
      return;
    }
    if (this.left) return;
    this.fallbackPending = false;
    await this.adopt(next, this.lastPosition);
  }

  /** `decide` mit `sessionId` für frische URLs (oder eine andere Version nach einem Grabstein). */
  private async refresh(decision: DecideResponse, mediaGone: boolean): Promise<void> {
    try {
      const next = await this.decide({ sessionId: decision.sessionId, positionTicks: this.lastPosition });
      if (this.left) return;
      await this.adopt(next, this.lastPosition);
    } catch (error) {
      if (this.left) return;
      const message = decideMessage(error);
      if (mediaGone || message === 'unavailable') {
        this.halt('unavailable');
        return;
      }
      if (message !== undefined) {
        this.halt(message);
        return;
      }
      this.wait(() => {
        this.refreshedUrls = false;
        void this.recover(false);
      });
    }
  }

  private async onEnded(reason: SessionEndReason): Promise<void> {
    switch (reason) {
      case 'timeout':
        await this.restartNew();
        return;
      case 'replaced':
      case 'advanced':
        this.halt('replaced', false);
        return;
      case 'revoked':
        this.reporter?.stop();
        this.reporter = undefined;
        this.busy = false;
        this.setView({ kind: 'signIn' });
        return;
      case 'stopped':
        this.halt('stopped', false);
        return;
    }
  }

  /** Neue Session ab der letzten Position (`Timeout` oder unbekannte Session). */
  private async restartNew(): Promise<void> {
    this.retriedSameUrl = false;
    this.refreshedUrls = false;
    await this.begin({ positionTicks: this.lastPosition });
  }

  private halt(message: PlayerMessage, canRetry = true): void {
    this.busy = false;
    if (!canRetry) {
      this.reporter?.stop();
      this.reporter = undefined;
    }
    this.setView({ kind: 'message', message, canRetry });
  }

  private wait(then: () => void): void {
    const delayMs = backoffMs(this.attempt);
    this.attempt += 1;
    this.setView({ kind: 'waiting', delayMs });
    this.cancelTimer();
    this.timer = this.timers.setTimeout(() => {
      this.timer = undefined;
      if (!this.left) then();
    }, delayMs);
  }

  private cancelTimer(): void {
    if (this.timer !== undefined) this.timers.clearTimeout(this.timer);
    this.timer = undefined;
  }

  private setView(view: PlayerView): void {
    this.view = view;
    this.deps.onView(view);
  }
}
