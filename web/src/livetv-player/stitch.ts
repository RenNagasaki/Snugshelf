// Client stitching of a channel (now, preload, advance at the boundary), plan `m6-stitch`.
import { toProblem, type Problem } from '../api/problem';
import type { components } from '../api/schema.gen';
import { applyStoredOutput } from '../player/audioOutput';
import { detectDeviceProfile } from '../player/deviceProfile';
import { loadHls } from '../player/hls';
import { createMediaEngine, type EngineTimers, type MediaEngine, type MediaEngineOptions } from '../player/mediaEngine';
import {
  secondsToTicks,
  startProgressReporter,
  type ProgressReporter,
  type ProgressReporterOptions,
  type ProgressWindow,
  type SessionView,
} from '../player/progress';
import { parseSessionEvent } from '../player/sessionEvents';
import { imageUrl } from '../ui/items';
import {
  LiveEngineUnavailable,
  type ChannelPlayResponse,
  type LiveEndReason,
  type LiveEngine,
  type LiveEngineFactory,
  type LiveEngineHost,
  type LiveEngineState,
  type ProgramView,
} from './engine';
import './stitch.css';

type DecideResponse = components['schemas']['DecideResponse'];
type DecideRequest = components['schemas']['DecideRequest'];
type NowView = components['schemas']['NowView'];
type SessionEndReason = components['schemas']['SessionEndReason'];

/** Fired on the overlay element when the engine had to mute itself (autoplay refused). */
export const stitchMutedEvent = 'stitch-muted'; // CustomEvent<{ readonly muted: boolean }>

/** The visible element and its decision, for the subtitle overlay; null for every other engine. */
export interface StitchView {
  readonly video: HTMLVideoElement;
  readonly decision: DecideResponse;
}

export interface StitchViewSource {
  current(): StitchView | null;
  subscribe(listener: () => void): () => void;
}

interface StitchRegistration {
  readonly overlay: HTMLElement;
  readonly view: StitchViewSource;
}

const stitchEngines = new WeakMap<LiveEngine, StitchRegistration>();

/** For the engine only: registers its overlay element and view source (WeakMap keyed by the engine object). */
export function registerStitchEngine(engine: LiveEngine, overlay: HTMLElement, view: StitchViewSource): void {
  stitchEngines.set(engine, { overlay, view });
}

/** The element above the picture of a stitch engine; null for every other engine (or null). */
export function stitchOverlayOf(engine: LiveEngine | null): HTMLElement | null {
  return engine === null ? null : (stitchEngines.get(engine)?.overlay ?? null);
}

export function stitchViewOf(engine: LiveEngine | null): StitchViewSource | null {
  return engine === null ? null : (stitchEngines.get(engine)?.view ?? null);
}

/** A correction seek only when the shown position is further off than this. */
export const correctionThresholdMs = 500;
/** No correction seek when the program has this much or less left. */
export const correctionMinRemainingMs = 2000;
/** Correction seeks only within this time after the first frame. */
export const correctionWindowMs = 5000;
export const maxCorrections = 2;
/** Cap of the expected seek latency added to a correction target. */
export const correctionLatencyCapMs = 2000;
/** State `timeshift` while the picture is further behind the planned position than this. */
export const timeshiftThresholdMs = 1000;
/** Tick of the out-point and preload check on the element position. */
export const outPointTimerMs = 50;
/** Delay of the one retry of a refused preload `decide`. */
export const preloadRetryMs = 1000;
/** Interval of the `now` re-check while a slate is shown. */
export const slateRecheckMs = 60_000;

const defaultStallSeconds = 10;
const ticksPerMs = 10_000;
const nullDecisionCodes: Readonly<Partial<Record<number, ReadonlySet<string>>>> = {
  404: new Set(['item.not_found']),
  409: new Set(['playback.not_playable', 'playback.parts_unavailable', 'playback.parts_incompatible']),
};
const limitCodes: ReadonlySet<string> = new Set(['playback.limit_reached', 'livetv.capacity']);

/** The decide refusals that make a program a slate (null-decision rule of wave 0e). */
export function isNullDecisionFailure(problem: Problem): boolean {
  return nullDecisionCodes[problem.status]?.has(problem.code) === true;
}

export interface StitchTimers extends EngineTimers {
  setTimeout(handler: () => void, ms: number): number;
  clearTimeout(id: number): void;
}

export interface StitchDeps {
  now(): number;
  readonly timers: StitchTimers;
  createVideo(): HTMLVideoElement;
  createMediaEngine(options: MediaEngineOptions): MediaEngine;
  startReporter(options: ProgressReporterOptions): ProgressReporter;
  readonly progressWindow?: ProgressWindow;
  /** Calls `callback` with the media time of the next presented frame; false where the element reports no frames. */
  readonly requestFrame?: (video: HTMLVideoElement, callback: (mediaTimeSeconds: number) => void) => boolean;
}

interface Current {
  readonly sessionId: string;
  readonly decision: DecideResponse;
  readonly program: ProgramView;
  readonly next: ProgramView | null;
  readonly video: HTMLVideoElement;
  reporter: ProgressReporter | null;
  /** The first progress answered 200: the server committed the promotion. */
  promoted: boolean;
  finalTicks: number | null;
}

interface PreloadedNext {
  readonly kind: 'session';
  readonly sessionId: string;
  readonly decision: DecideResponse;
  readonly program: ProgramView;
  readonly next: ProgramView | null;
}

type NextUp = PreloadedNext | { readonly kind: 'slate'; readonly program: ProgramView; readonly next: ProgramView | null };

interface Slate {
  readonly program: ProgramView;
  readonly next: ProgramView | null;
  anchor: string | null;
  entryShownMs: number;
  entryLocalMs: number;
  endLocalMs: number;
}

interface Correction {
  readonly loadStartedAt: number;
  readonly direct: boolean;
  /** After a swap the load latency is unknown; the expected latency is the engine's last measured seek. */
  readonly afterSwap: boolean;
  firstFrameAt: number | null;
  count: number;
  seekStartedAt: number | null;
  seekLatencyMs: number | null;
}

type SessionRole = 'current' | 'preload' | 'anchor';

const num = (value: number | string) => Number(value);
const startsAtMs = (program: ProgramView) => Date.parse(program.startsAt);
const endsAtMs = (program: ProgramView) => Date.parse(program.endsAt);

const realDeps: StitchDeps = {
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
    const video = document.createElement('video');
    // The output device chosen in the player holds on Live TV too (D155).
    void applyStoredOutput(video);
    return video;
  },
  createMediaEngine,
  startReporter: startProgressReporter,
  requestFrame: (video, callback) => {
    if (typeof video.requestVideoFrameCallback !== 'function') return false;
    video.requestVideoFrameCallback((_now, metadata) => {
      callback(metadata.mediaTime);
    });
    return true;
  },
};

async function playRefusal(video: HTMLVideoElement): Promise<string | null> {
  try {
    await video.play();
    return null;
  } catch (error) {
    const name = (error as { name?: unknown } | null)?.name;
    return typeof name === 'string' ? name : 'unknown';
  }
}

const haveFutureData = 3;

function onceCanPlay(video: HTMLVideoElement, callback: () => void) {
  if (video.readyState >= haveFutureData) {
    callback();
    return;
  }
  video.addEventListener('canplay', callback, { once: true });
}

/** Calls back on the first `canplay` outside a seek, else on the next `seeked` (start order of live HLS, LIVE_TV). */
function onceSettled(video: HTMLVideoElement, callback: () => void) {
  if (video.readyState >= haveFutureData && !video.seeking) {
    callback();
    return;
  }
  const settle = () => {
    if (video.seeking) return;
    video.removeEventListener('canplay', settle);
    video.removeEventListener('seeked', settle);
    callback();
  };
  video.addEventListener('canplay', settle);
  video.addEventListener('seeked', settle);
}

/**
 * Stitch engine (D-7 and D-12 of plan `m6-stitch`): two `<video>` elements, the visible one and the standby one that
 * holds the preloaded next program; one normal session per program, swapped at the out-point.
 */
export function createStitchEngineWith(deps: StitchDeps): LiveEngineFactory {
  return (play: ChannelPlayResponse, host: LiveEngineHost): LiveEngine => {
    const stitch = play.stitch;
    if (stitch === null || stitch === undefined) throw new LiveEngineUnavailable('clientStitching');
    return new StitchEngine(deps, stitch.now, stitch.decision, num(stitch.preloadLeadSeconds), host).engine;
  };
}

export const createStitchEngine: LiveEngineFactory = createStitchEngineWith(realDeps);

class StitchEngine {
  readonly engine: LiveEngine;
  private readonly root: HTMLDivElement;
  private readonly slateElement: HTMLDivElement;
  private readonly overlay: HTMLDivElement;
  private visible: HTMLVideoElement;
  private standby: HTMLVideoElement;
  private readonly mediaEngines = new Map<HTMLVideoElement, MediaEngine>();
  private readonly tracked = new Map<string, SessionRole>();
  private readonly viewListeners = new Set<() => void>();
  private readonly slatedPrograms = new Set<string>();
  private readonly mediaRetried = new Set<string>();
  private readonly serverOffsetMs: number;
  private readonly leadMs: number;
  private viewSnapshot: StitchView | null = null;
  private current: Current | null = null;
  private nextUp: NextUp | null = null;
  private slate: Slate | null = null;
  private correction: Correction | null = null;
  /** Seek-to-frame time of the engine's last correction seek. */
  private seekLatencyMs: number | null = null;
  private slateTimer: number | null = null;
  private slateCheckBusy = false;
  private held: { remainingMs: number; lastAt: number } | null = null;
  private preloadBusy = false;
  private preloadFailures = 0;
  private preloadRetryTimer: number | null = null;
  private paused = false;
  private pausedAt = 0;
  private shifted = false;
  private timedOutWhilePaused = false;
  private buffering = false;
  private frameSeen = false;
  private firstFrameReported = false;
  private lastShownMs: number | null = null;
  private lastState: LiveEngineState = 'starting';
  private stallSeconds = defaultStallSeconds;
  private epoch = 0;
  private halted = false;
  private stopped = false;
  private ticker: number | null = null;
  private unsubscribe: (() => void) | null = null;
  private muted = false;
  private volume = 1;

  constructor(
    private readonly deps: StitchDeps,
    private readonly tuneNow: NowView,
    private readonly tuneDecision: DecideResponse | null,
    leadSeconds: number,
    private readonly host: LiveEngineHost,
  ) {
    this.serverOffsetMs = Date.parse(tuneNow.serverTime) - deps.now();
    this.leadMs = leadSeconds * 1000;
    this.root = document.createElement('div');
    this.root.className = 'stitch';
    this.visible = this.createVideo();
    this.standby = this.createVideo();
    this.slateElement = document.createElement('div');
    this.slateElement.className = 'stitch-slate';
    this.slateElement.hidden = true;
    this.overlay = document.createElement('div');
    this.overlay.className = 'stitch-overlay';
    this.root.append(this.visible, this.standby, this.slateElement, this.overlay);
    this.markVisible();

    this.engine = {
      canGoLive: true,
      start: () => this.start(),
      stop: () => this.stop(),
      pause: () => {
        this.pause();
      },
      resume: () => this.resume(),
      goLive: () => this.retune(),
      setMuted: (muted) => {
        this.setMuted(muted);
      },
      setVolume: (volume) => {
        this.setVolume(volume);
      },
      canSeek: false,
      seekRange: () => null,
      seekTo: () => Promise.resolve(),
      pictureInPictureElement: () => null,
      shownAt: () => {
        const shown = this.shownMs();
        return shown === null ? null : new Date(shown);
      },
    };
    registerStitchEngine(this.engine, this.overlay, {
      current: () => this.viewSnapshot,
      subscribe: (listener) => {
        this.viewListeners.add(listener);
        return () => {
          this.viewListeners.delete(listener);
        };
      },
    });
  }

  private get services() {
    return this.host.services;
  }

  private serverNow(): number {
    return this.deps.now() + this.serverOffsetMs;
  }

  private createVideo(): HTMLVideoElement {
    const video = this.deps.createVideo();
    video.className = 'stitch-video';
    video.playsInline = true;
    video.preload = 'auto';
    video.addEventListener('playing', () => {
      if (video !== this.visible) return;
      this.buffering = false;
      this.onFrame();
    });
    video.addEventListener('waiting', () => {
      if (video !== this.visible) return;
      this.buffering = true;
      this.emitState();
    });
    video.addEventListener('seeked', () => {
      const correction = this.correction;
      if (video !== this.visible || correction?.seekStartedAt == null) return;
      const latency = this.deps.now() - correction.seekStartedAt;
      correction.seekLatencyMs ??= latency;
      this.seekLatencyMs = latency;
      correction.seekStartedAt = null;
    });
    video.addEventListener('ended', () => {
      if (video !== this.visible || this.current === null || this.held !== null) return;
      this.held = { remainingMs: Math.max(0, num(this.current.program.outPointMs) - video.currentTime * 1000), lastAt: this.deps.now() };
    });
    return video;
  }

  private markVisible() {
    this.visible.classList.remove('stitch-video-standby');
    this.standby.classList.add('stitch-video-standby');
  }

  private notifyView() {
    const current = this.current;
    this.viewSnapshot = current === null || this.slate !== null ? null : { video: current.video, decision: current.decision };
    for (const listener of [...this.viewListeners]) listener();
  }

  private async start(): Promise<void> {
    this.host.container.append(this.root);
    this.unsubscribe = this.services.events.subscribe((event) => {
      if (event.type === 'channel') {
        if (this.programsChanged(event.data)) void this.recheckSlate();
        return;
      }
      const data = parseSessionEvent(event);
      if (data?.state === 'ended') this.sessionEnded(data.sessionId, data.endReason);
    });
    this.ticker = this.deps.timers.setInterval(() => {
      this.tick();
    }, outPointTimerMs);
    void this.loadStallSeconds();
    const { program, next } = this.tuneNow;
    if (this.tuneDecision === null) {
      if (program.itemId !== null) this.slatedPrograms.add(String(program.id));
      this.enterSlate(program, next, null, this.serverNow());
      return;
    }
    await this.tune(this.tuneDecision, program, next, this.epoch);
  }

  private async loadStallSeconds() {
    try {
      const result = await this.services.api.GET('/api/v1/system/info');
      const value = Number(result.data?.stallSeconds);
      if (result.response.ok && value > 0) this.stallSeconds = value;
    } catch {
      // stays at the default
    }
  }

  private halt() {
    this.halted = true;
    this.epoch += 1;
    if (this.ticker !== null) this.deps.timers.clearInterval(this.ticker);
    this.ticker = null;
    this.clearPreloadRetry();
    this.clearSlateTimer();
    this.current?.reporter?.stop();
    this.visible.pause();
    this.standby.pause();
  }

  private end(reason: LiveEndReason) {
    if (this.halted) return;
    this.halt();
    this.host.onEnded(reason);
  }

  private fail(code: string) {
    if (this.halted) return;
    this.halt();
    this.host.onError(code);
  }

  /** Preload first, then the last progress and `DELETE` of the current session; the overlay's children stay. */
  private async stop(): Promise<void> {
    if (this.stopped) return;
    this.stopped = true;
    const current = this.current;
    const reporter = current?.reporter ?? null;
    const preload = this.nextUp?.kind === 'session' ? this.nextUp.sessionId : null;
    const anchor = this.slate?.anchor ?? null;
    this.halted = true;
    this.epoch += 1;
    if (this.ticker !== null) this.deps.timers.clearInterval(this.ticker);
    this.ticker = null;
    this.clearPreloadRetry();
    this.clearSlateTimer();
    this.unsubscribe?.();
    this.unsubscribe = null;
    this.visible.pause();
    this.standby.pause();
    this.nextUp = null;
    try {
      if (preload !== null && this.tracked.has(preload)) await this.deleteSession(preload);
      if (current !== null && this.tracked.has(current.sessionId)) {
        if (reporter !== null) await reporter.report();
        reporter?.stop();
        await this.deleteSession(current.sessionId);
      } else {
        reporter?.stop();
      }
      if (anchor !== null && this.tracked.has(anchor)) await this.deleteSession(anchor);
    } finally {
      this.tracked.clear();
      for (const media of this.mediaEngines.values()) media.destroy();
      this.mediaEngines.clear();
      this.root.remove();
    }
  }

  private async deleteSession(id: string) {
    const request = new Request(`${this.services.baseUrl}/api/v1/sessions/${encodeURIComponent(id)}`, { method: 'DELETE' });
    try {
      await this.services.session.fetch(request);
    } catch {
      // the server ends it by timeout
    }
  }

  private loadInto(video: HTMLVideoElement, decision: DecideResponse, startSeconds: number): Promise<void> {
    this.mediaEngines.get(video)?.destroy();
    const media = this.deps.createMediaEngine({
      video,
      loadHls,
      stallSeconds: this.stallSeconds,
      timers: this.deps.timers,
      onFailure: () => {
        if (this.mediaEngines.get(video) === media) this.mediaFailed(video);
      },
    });
    this.mediaEngines.set(video, media);
    this.setTracks(video, decision);
    video.muted = this.muted;
    video.volume = this.volume;
    return media.load({ url: imageUrl(this.services.baseUrl, decision.streamUrl), mode: decision.mode }, startSeconds, false);
  }

  private setTracks(video: HTMLVideoElement, decision: DecideResponse) {
    for (const track of [...video.querySelectorAll('track')]) track.remove();
    for (const subtitle of decision.subtitles) {
      const track = document.createElement('track');
      track.kind = 'subtitles';
      track.src = imageUrl(this.services.baseUrl, subtitle.url);
      track.dataset.streamId = subtitle.streamId;
      if (subtitle.language !== null && subtitle.language !== '') track.srclang = subtitle.language;
      track.label = decision.subtitleTracks.find((o) => o.streamId === subtitle.streamId)?.title ?? subtitle.language ?? '';
      video.append(track);
    }
  }

  private dropEngine(video: HTMLVideoElement) {
    this.mediaEngines.get(video)?.destroy();
    this.mediaEngines.delete(video);
  }

  /**
   * Plays the visible element. A refused autoplay retries muted, an aborted play() (a load interrupted it) retries once
   * the element can play; any other or repeated refusal reports paused, so Resume plays it with the user's gesture.
   */
  private async playVisible(afterAbort = false): Promise<void> {
    const video = this.visible;
    let refusal = await playRefusal(video);
    if (refusal === null || this.playSuperseded(video)) return;
    if (refusal === 'AbortError' && !afterAbort) {
      onceCanPlay(video, () => {
        if (!this.playSuperseded(video)) void this.playVisible(true);
      });
      return;
    }
    if (refusal === 'NotAllowedError' && !video.muted) {
      this.setMuted(true);
      this.overlay.dispatchEvent(new CustomEvent(stitchMutedEvent, { detail: { muted: true } }));
      refusal = await playRefusal(video);
      if (refusal === null || this.playSuperseded(video)) return;
    }
    console.warn('stitch: play() refused', refusal);
    this.pause();
  }

  private playSuperseded(video: HTMLVideoElement): boolean {
    return this.halted || video !== this.visible || this.paused;
  }

  private setMuted(muted: boolean) {
    this.muted = muted;
    this.visible.muted = muted;
    this.standby.muted = muted;
  }

  private setVolume(volume: number) {
    this.volume = Math.min(1, Math.max(0, volume));
    this.visible.volume = this.volume;
    this.standby.volume = this.volume;
    this.setMuted(this.volume === 0);
  }

  private startFrameLoop(video: HTMLVideoElement) {
    const request = this.deps.requestFrame;
    if (request === undefined) return;
    const loop = () =>
      request(video, (mediaTime) => {
        if (this.halted || video !== this.visible || this.current?.video !== video) return;
        this.onFrame();
        this.checkOutPoint(mediaTime * 1000);
        loop();
      });
    loop();
  }

  private onFrame() {
    if (this.current !== null && this.correction !== null && this.correction.firstFrameAt === null) this.correction.firstFrameAt = this.deps.now();
    if (this.current !== null && !this.frameSeen) {
      this.frameSeen = true;
      this.reportFirstFrame();
    }
    this.emitState();
  }

  private reportFirstFrame() {
    if (this.firstFrameReported) return;
    this.firstFrameReported = true;
    this.host.onFirstFrame(new Date(this.deps.now()));
  }

  private startCurrent(decision: DecideResponse, program: ProgramView, next: ProgramView | null, video: HTMLVideoElement, promoted: boolean): Current {
    const current: Current = { sessionId: decision.sessionId, decision, program, next, video, reporter: null, promoted, finalTicks: null };
    this.current = current;
    this.tracked.set(decision.sessionId, 'current');
    return current;
  }

  private startReporter(current: Current): ProgressReporter {
    const reporter = this.deps.startReporter({
      fetch: this.services.session.fetch,
      baseUrl: this.services.baseUrl,
      sessionId: current.sessionId,
      source: {
        positionTicks: () => current.finalTicks ?? secondsToTicks(current.video.currentTime),
        paused: () => current.video.paused,
      },
      onSession: (session: SessionView) => {
        current.promoted = true;
        if (session.state === 'ended') this.sessionEnded(session.id, session.endReason ?? null);
      },
      ...(this.deps.progressWindow === undefined ? {} : { window: this.deps.progressWindow }),
    });
    current.reporter = reporter;
    return reporter;
  }

  /** Session tracking table of D-7: the engine reacts only to ends it did not cause itself. */
  private sessionEnded(id: string, reason: SessionEndReason | null | undefined) {
    const role = this.tracked.get(id);
    if (role === undefined || this.halted) return;
    this.tracked.delete(id);
    if (role === 'preload') {
      if (this.nextUp?.kind === 'session' && this.nextUp.sessionId === id) {
        this.nextUp = null;
        this.dropEngine(this.standby);
      }
      this.preloadBusy = false;
      return;
    }
    if (role === 'anchor') {
      if (this.slate !== null) this.slate.anchor = null;
      return;
    }
    if (reason === 'replaced' || reason === 'stopped') {
      this.end(reason);
      return;
    }
    if (reason === 'timeout' && this.paused) {
      this.timedOutWhilePaused = true;
      return;
    }
    void this.retune();
  }

  private plannedSeconds(program: ProgramView): number {
    return (num(program.inPointMs) + (this.serverNow() - startsAtMs(program))) / 1000;
  }

  private async tune(decision: DecideResponse, program: ProgramView, next: ProgramView | null, epoch: number): Promise<void> {
    this.leaveSlate();
    const video = this.visible;
    this.resetProgramState();
    const current = this.startCurrent(decision, program, next, video, true);
    this.startReporter(current);
    this.frameSeen = false;
    this.buffering = false;
    this.correction = {
      loadStartedAt: this.deps.now(),
      direct: decision.mode === 'directPlay',
      afterSwap: false,
      firstFrameAt: null,
      count: 0,
      seekStartedAt: null,
      seekLatencyMs: null,
    };
    this.host.onProgram({ program, next });
    this.notifyView();
    await this.loadInto(video, decision, this.plannedSeconds(program));
    if (epoch !== this.epoch) return;
    this.startFrameLoop(video);
    // Linux WebKit refused (NotSupportedError) or froze a play() overlapping the hls.js start seek (E2E, 2026-12-05).
    onceSettled(video, () => {
      if (epoch === this.epoch && !this.playSuperseded(video)) void this.playVisible();
    });
  }

  private resetProgramState() {
    this.held = null;
    this.lastShownMs = null;
    this.correction = null;
    this.preloadFailures = 0;
    this.clearPreloadRetry();
  }

  private async decide(itemId: string, positionTicks: number, preloadFor: string | null) {
    const request = this.host.playRequest;
    const body: DecideRequest = {
      itemId,
      deviceProfile: request.deviceProfile ?? detectDeviceProfile(),
      channelId: this.host.channelId,
      positionTicks,
      subtitleOff: false,
      ...(request.maxBitrate == null ? {} : { maxBitrate: request.maxBitrate }),
      ...(request.uiLanguage == null ? {} : { uiLanguage: request.uiLanguage }),
      ...(preloadFor === null ? {} : { preloadFor }),
    };
    const result = await this.services.api.POST('/api/v1/playback/decide', { body });
    if (result.response.ok && result.data !== undefined) return { decision: result.data, problem: null };
    return { decision: null, problem: toProblem(result.response.status, result.error) };
  }

  private async fetchNow(at: string | null) {
    const result = await this.services.api.GET('/api/v1/channels/{id}/now', {
      params: { path: { id: this.host.channelId }, ...(at === null ? {} : { query: { at } }) },
    });
    if (result.response.ok && result.data !== undefined) return { now: result.data, problem: null };
    return { now: null, problem: toProblem(result.response.status, result.error) };
  }

  private delay(ms: number): Promise<void> {
    return new Promise((resolve) => {
      this.deps.timers.setTimeout(resolve, ms);
    });
  }

  private refuse(problem: Problem) {
    if (problem.status === 401 && problem.code === 'auth.token_revoked') this.end('revoked');
    else if (problem.status === 429 && limitCodes.has(problem.code)) this.end('limit');
    else this.fail(problem.code);
  }

  /** Final progress of the current session (when the engine still tracks it), then `now` and `decide` at the planned position. */
  private async retune(): Promise<void> {
    if (this.halted) return;
    this.epoch += 1;
    const epoch = this.epoch;
    this.dropNextUp();
    const old = this.current;
    const oldOpen = old !== null && this.tracked.has(old.sessionId);
    const slateAnchor = this.slate?.anchor ?? null;
    this.current = null;
    this.slate = null;
    this.clearSlateTimer();
    this.resetProgramState();
    this.paused = false;
    this.shifted = false;
    this.timedOutWhilePaused = false;
    if (old !== null) {
      this.tracked.delete(old.sessionId);
      if (oldOpen && old.reporter !== null) await old.reporter.report();
      old.reporter?.stop();
    }
    this.visible.pause();
    if (slateAnchor !== null) this.tracked.delete(slateAnchor);
    if (epoch !== this.epoch) return;
    const anchor = oldOpen ? old.sessionId : slateAnchor;

    let now: NowView | null = null;
    for (let attempt = 0; now === null; attempt += 1) {
      const answer = await this.fetchNow(null);
      if (epoch !== this.epoch) return;
      if (answer.now !== null) {
        now = answer.now;
      } else if (answer.problem.status === 404 && attempt === 0) {
        // A schedule edit sets the rating stale until its job ran (LIVE_TV "Removed media").
        await this.delay(this.stallSeconds * 1000);
        if (epoch !== this.epoch) return;
      } else if (answer.problem.status === 404) {
        this.end('gone');
        return;
      } else {
        this.refuse(answer.problem);
        return;
      }
    }

    const { program, next } = now;
    if (program.itemId === null || this.slatedPrograms.has(String(program.id))) {
      this.enterSlate(program, next, anchor, this.serverNow());
      return;
    }
    const position = Math.max(0, Math.round(this.plannedSeconds(program) * 1000)) * ticksPerMs;
    const answer = await this.decide(program.itemId, position, null);
    if (epoch !== this.epoch) return;
    if (answer.decision === null) {
      if (isNullDecisionFailure(answer.problem)) {
        this.slatedPrograms.add(String(program.id));
        this.enterSlate(program, next, anchor, this.serverNow());
      } else {
        this.refuse(answer.problem);
      }
      return;
    }
    await this.tune(answer.decision, program, next, epoch);
  }

  private mediaFailed(video: HTMLVideoElement) {
    if (this.halted) return;
    const current = this.current;
    if (current?.video !== video || video !== this.visible) {
      if (this.nextUp?.kind === 'session' && video === this.standby) {
        this.tracked.delete(this.nextUp.sessionId);
        this.nextUp = null;
        this.dropEngine(video);
        this.preloadFailures += 1;
        this.preloadBusy = false;
      }
      return;
    }
    const id = String(current.program.id);
    if (!this.mediaRetried.has(id)) {
      this.mediaRetried.add(id);
      void this.retune();
      return;
    }
    // The re-tune of this program failed the same way: end its session and show the slate, never tune it again.
    this.slatedPrograms.add(id);
    this.tracked.delete(current.sessionId);
    current.reporter?.stop();
    void this.deleteSession(current.sessionId);
    this.current = null;
    this.dropNextUp();
    this.enterSlate(current.program, current.next, null, this.serverNow());
  }

  private enterSlate(program: ProgramView, next: ProgramView | null, anchor: string | null, entryShownMs: number) {
    const now = this.deps.now();
    this.resetProgramState();
    this.current = null;
    this.visible.pause();
    if (anchor !== null) this.tracked.set(anchor, 'anchor');
    this.slate = { program, next, anchor, entryShownMs, entryLocalMs: now, endLocalMs: now + (endsAtMs(program) - entryShownMs) };
    this.slateElement.hidden = false;
    this.clearSlateTimer();
    this.slateTimer = this.deps.timers.setInterval(() => {
      void this.recheckSlate();
    }, slateRecheckMs);
    this.notifyView();
    this.host.onProgram({ program, next });
    this.reportFirstFrame();
    this.emitState();
  }

  private leaveSlate() {
    this.slate = null;
    this.slateElement.hidden = true;
    this.clearSlateTimer();
  }

  private isSlate(slate: Slate): boolean {
    return this.slate === slate;
  }

  private clearSlateTimer() {
    if (this.slateTimer !== null) this.deps.timers.clearInterval(this.slateTimer);
    this.slateTimer = null;
  }

  private programsChanged(data: string): boolean {
    try {
      const payload = JSON.parse(data) as { channelId?: unknown; change?: unknown } | null;
      return payload?.channelId === this.host.channelId && payload.change === 'programs';
    } catch {
      return false;
    }
  }

  /** A schedule rebuild can replace the item-less program of a slate: tune in once `now` has an item. */
  private async recheckSlate() {
    const slate = this.slate;
    if (slate === null || this.slateCheckBusy || this.halted) return;
    this.slateCheckBusy = true;
    const epoch = this.epoch;
    try {
      const answer = await this.fetchNow(null);
      if (epoch !== this.epoch || !this.isSlate(slate) || answer.now === null) return;
      const program = answer.now.program;
      if (program.itemId === null || this.slatedPrograms.has(String(program.id))) return;
      await this.retune();
    } finally {
      this.slateCheckBusy = false;
    }
  }

  private slateTick(slate: Slate) {
    if (this.paused) return;
    const remaining = slate.endLocalMs - this.deps.now();
    if (slate.anchor !== null && remaining <= this.leadMs) this.maybePreload(slate.anchor, slate.program, slate.next);
    if (remaining > 0) return;
    const up = this.nextUp;
    if (up?.kind === 'session') {
      this.becomeCurrent(up, null, slate.anchor);
    } else if (up?.kind === 'slate') {
      this.nextUp = null;
      this.enterSlate(up.program, up.next, slate.anchor, this.shifted ? startsAtMs(up.program) : this.serverNow());
    } else {
      void this.retune();
    }
  }

  private clearPreloadRetry() {
    if (this.preloadRetryTimer !== null) this.deps.timers.clearTimeout(this.preloadRetryTimer);
    this.preloadRetryTimer = null;
  }

  private dropNextUp() {
    const up = this.nextUp;
    this.nextUp = null;
    this.preloadBusy = false;
    this.clearPreloadRetry();
    if (up?.kind === 'session') {
      this.tracked.delete(up.sessionId);
      this.dropEngine(this.standby);
    }
  }

  private maybePreload(anchor: string, program: ProgramView, next: ProgramView | null) {
    if (this.nextUp !== null || this.preloadBusy || this.preloadFailures >= 2 || this.preloadRetryTimer !== null) return;
    this.preloadBusy = true;
    void this.preload(anchor, program, next, this.epoch);
  }

  private preloadFailed(epoch: number) {
    if (epoch !== this.epoch) return;
    this.preloadFailures += 1;
    if (this.preloadFailures < 2) {
      this.preloadRetryTimer = this.deps.timers.setTimeout(() => {
        this.preloadRetryTimer = null;
        this.preloadBusy = false;
      }, preloadRetryMs);
    }
  }

  /** `now?at=` the next program's start (it and the one after), then `decide` with `preloadFor`, loaded paused. */
  private async preload(anchor: string, program: ProgramView, next: ProgramView | null, epoch: number) {
    const answer = await this.fetchNow(next?.startsAt ?? program.endsAt);
    if (epoch !== this.epoch) return;
    if (answer.now === null) {
      this.preloadFailed(epoch);
      return;
    }
    const target = answer.now.program;
    const after = answer.now.next;
    if (target.itemId === null || this.slatedPrograms.has(String(target.id))) {
      this.nextUp = { kind: 'slate', program: target, next: after };
      this.preloadBusy = false;
      return;
    }
    const decided = await this.decide(target.itemId, num(target.inPointMs) * ticksPerMs, anchor);
    if (epoch !== this.epoch) {
      if (decided.decision !== null) void this.deleteSession(decided.decision.sessionId);
      return;
    }
    if (decided.decision === null) {
      if (!isNullDecisionFailure(decided.problem)) {
        this.preloadFailed(epoch);
      } else if (this.shifted) {
        void this.retune();
      } else {
        this.slatedPrograms.add(String(target.id));
        this.nextUp = { kind: 'slate', program: target, next: after };
        this.preloadBusy = false;
      }
      return;
    }
    const decision = decided.decision;
    this.tracked.set(decision.sessionId, 'preload');
    this.nextUp = { kind: 'session', sessionId: decision.sessionId, decision, program: target, next: after };
    this.preloadBusy = false;
    await this.loadInto(this.standby, decision, num(target.inPointMs) / 1000);
  }

  private tick() {
    if (this.halted) return;
    if (this.slate !== null) {
      this.slateTick(this.slate);
      return;
    }
    const current = this.current;
    if (current === null) return;
    let remaining: number;
    if (this.held !== null) {
      const now = this.deps.now();
      if (!this.paused) this.held.remainingMs -= now - this.held.lastAt;
      this.held.lastAt = now;
      remaining = this.held.remainingMs;
      if (remaining <= 0) {
        this.outPoint(current);
        return;
      }
    } else {
      const position = current.video.currentTime * 1000;
      if (this.checkOutPoint(position)) return;
      remaining = num(current.program.outPointMs) - position;
    }
    this.correct(current);
    if (!this.paused && current.promoted && remaining <= this.leadMs) this.maybePreload(current.sessionId, current.program, current.next);
    this.emitState();
  }

  private checkOutPoint(positionMs: number): boolean {
    const current = this.current;
    if (current === null || this.slate !== null || this.halted) return false;
    if (positionMs < num(current.program.outPointMs)) return false;
    this.outPoint(current);
    return true;
  }

  private outPoint(old: Current) {
    const up = this.nextUp;
    if (up?.kind === 'session') {
      this.becomeCurrent(up, old, null);
      return;
    }
    if (up?.kind === 'slate') {
      this.nextUp = null;
      this.tracked.delete(old.sessionId);
      this.current = null;
      this.enterSlate(up.program, up.next, old.sessionId, this.shifted ? startsAtMs(up.program) : this.serverNow());
      void this.finalReport(old);
      return;
    }
    void this.retune();
  }

  private async finalReport(old: Current) {
    old.finalTicks = num(old.program.outPointMs) * ticksPerMs;
    await old.reporter?.report();
    old.reporter?.stop();
  }

  /** Swap at once, then the old session's final progress, then the new session's first progress (promotion). */
  private becomeCurrent(up: PreloadedNext, old: Current | null, anchor: string | null) {
    if (old !== null) this.tracked.delete(old.sessionId);
    if (anchor !== null) this.tracked.delete(anchor);
    const previous = this.visible;
    this.visible = this.standby;
    this.standby = previous;
    this.markVisible();
    previous.pause();
    this.leaveSlate();
    this.resetProgramState();
    this.nextUp = null;
    this.preloadBusy = false;
    const current = this.startCurrent(up.decision, up.program, up.next, this.visible, false);
    if (!this.shifted) {
      this.correction = {
        loadStartedAt: this.deps.now(),
        direct: up.decision.mode === 'directPlay',
        afterSwap: true,
        firstFrameAt: null,
        count: 0,
        seekStartedAt: null,
        seekLatencyMs: null,
      };
    }
    void this.playVisible();
    this.dropEngine(previous);
    this.startFrameLoop(this.visible);
    this.notifyView();
    this.host.onProgram({ program: up.program, next: up.next });
    this.emitState();
    const epoch = this.epoch;
    void (async () => {
      if (old !== null) {
        old.finalTicks = num(old.program.outPointMs) * ticksPerMs;
        await old.reporter?.report();
      }
      if (epoch === this.epoch && this.current === current && !this.halted) await this.startReporter(current).report();
      old?.reporter?.stop();
    })();
  }

  private correct(current: Current) {
    const correction = this.correction;
    if (correction?.firstFrameAt == null || correction.seekStartedAt !== null || correction.count >= maxCorrections) return;
    const now = this.deps.now();
    if (now - correction.firstFrameAt > correctionWindowMs) {
      this.correction = null;
      return;
    }
    const planned = this.serverNow();
    if (endsAtMs(current.program) - planned <= correctionMinRemainingMs) return;
    const shown = this.shownMs();
    if (shown === null || Math.abs(planned - shown) <= correctionThresholdMs) return;
    const loadLatency = correction.firstFrameAt - correction.loadStartedAt;
    const firstLatency =
      correction.direct || correction.afterSwap ? (this.seekLatencyMs ?? (correction.direct ? 0 : loadLatency)) : loadLatency;
    const latency = Math.min(correction.count === 0 ? firstLatency : (correction.seekLatencyMs ?? this.seekLatencyMs ?? 0), correctionLatencyCapMs);
    correction.count += 1;
    correction.seekStartedAt = now;
    current.video.currentTime = (num(current.program.inPointMs) + (planned + latency - startsAtMs(current.program))) / 1000;
  }

  private shownMs(): number | null {
    const slate = this.slate;
    if (slate !== null) return slate.entryShownMs + ((this.paused ? this.pausedAt : this.deps.now()) - slate.entryLocalMs);
    const current = this.current;
    if (current === null) return this.lastShownMs;
    if (current.video.seeking && this.lastShownMs !== null) return this.lastShownMs;
    const shown = startsAtMs(current.program) + current.video.currentTime * 1000 - num(current.program.inPointMs);
    this.lastShownMs = shown;
    return shown;
  }

  private behindMs(): number {
    const shown = this.shownMs();
    return shown === null ? 0 : Math.max(0, this.serverNow() - shown);
  }

  private stateNow(): LiveEngineState {
    if (this.paused) return 'paused';
    if (this.slate === null && !this.frameSeen) return 'starting';
    if (this.slate === null && this.buffering) return 'buffering';
    return this.shifted && this.behindMs() > timeshiftThresholdMs ? 'timeshift' : 'playing';
  }

  private emitState() {
    if (this.halted) return;
    const state = this.stateNow();
    if (state === this.lastState) return;
    this.lastState = state;
    this.host.onState(state, this.behindMs());
  }

  private pause() {
    if (this.halted || this.paused) return;
    this.paused = true;
    this.pausedAt = this.deps.now();
    this.correction = null;
    if (this.slate === null) {
      this.visible.pause();
      void this.current?.reporter?.report();
    }
    this.lastState = 'paused';
    this.host.onState('paused', this.behindMs());
  }

  private async resume(): Promise<void> {
    if (this.halted || !this.paused) return;
    const pausedFor = this.deps.now() - this.pausedAt;
    this.paused = false;
    this.shifted = true;
    const slate = this.slate;
    if (slate !== null) {
      slate.entryLocalMs += pausedFor;
      slate.endLocalMs += pausedFor;
      this.emitState();
      return;
    }
    const current = this.current;
    if (current === null) return;
    if (this.timedOutWhilePaused) {
      this.timedOutWhilePaused = false;
      await this.redecidePaused(current);
      return;
    }
    if (this.held !== null) this.held.lastAt = this.deps.now();
    this.emitState();
    await this.playVisible();
    void current.reporter?.report();
  }

  /** The current session timed out during the pause: a new session of the same program at the paused position. */
  private async redecidePaused(old: Current) {
    this.epoch += 1;
    const epoch = this.epoch;
    this.dropNextUp();
    old.reporter?.stop();
    const itemId = old.program.itemId;
    if (itemId === null) {
      await this.retune();
      return;
    }
    const positionSeconds = old.video.currentTime;
    const answer = await this.decide(itemId, secondsToTicks(positionSeconds), null);
    if (epoch !== this.epoch) return;
    if (answer.decision === null) {
      if (isNullDecisionFailure(answer.problem)) await this.retune();
      else this.refuse(answer.problem);
      return;
    }
    this.resetProgramState();
    const current = this.startCurrent(answer.decision, old.program, old.next, this.visible, true);
    this.startReporter(current);
    this.notifyView();
    await this.loadInto(this.visible, answer.decision, positionSeconds);
    if (epoch !== this.epoch) return;
    this.startFrameLoop(this.visible);
    this.emitState();
    await this.playVisible();
  }
}
