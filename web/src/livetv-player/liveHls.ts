// Shared live HLS playback of a channel (l1 token, timeshift), filled by plan `m6-livehls`.
import i18n from 'i18next';
import type { components } from '../api/schema.gen';
import { applyStoredOutput } from '../player/audioOutput';
import { liveHlsConfig, loadLiveHls, type LiveHlsLike, type LiveHlsLoader, type LiveHlsModule, type LiveFragment, type LiveHlsTiming, type LiveLevelDetails } from '../player/hls';
import { progressIntervalMs } from '../player/progress';
import { imageUrl } from '../ui/items';
import { LiveEngineUnavailable, type LiveEndReason, type LiveEngine, type LiveEngineFactory, type LiveEngineHost, type LiveEngineState, type ProgramView } from './engine';
import './liveHls.css';

type LivePlay = components['schemas']['LivePlay'];
type SessionView = components['schemas']['SessionView'];
type SessionEndReason = components['schemas']['SessionEndReason'];

/** What the engine needs from its `<video>` (a fake in Vitest). */
export interface LiveVideoLike {
  currentTime: number;
  muted: boolean;
  volume: number;
  readonly paused: boolean;
  readonly seeking: boolean;
  play(): Promise<void>;
  pause(): void;
  load(): void;
  setAttribute(name: string, value: string): void;
  removeAttribute(name: string): void;
  remove(): void;
  canPlayType(type: string): string;
  /** Safari: program date-time of media time 0 of a native HLS stream (an invalid date while unknown). */
  getStartDate?: () => Date;
  /** Native HLS: the media range the playlist offers. */
  readonly seekable?: { readonly length: number; start(index: number): number; end(index: number): number };
  addEventListener(type: string, listener: () => void): void;
  removeEventListener(type: string, listener: () => void): void;
}

export interface LiveHlsDependencies {
  readonly loadHls: LiveHlsLoader;
  readonly createVideo: (container: HTMLElement) => LiveVideoLike;
}

/** Shown minus planned above this gets the one correction seek after the first frame (LIVE_TV S1). */
export const correctionThresholdMs = 250;
/** Cadence of the program check and the native stall watch. */
export const tickMs = 1000;
/** Native HLS only: the picture stands still this long while playing -> ask the server. */
export const nativeStallMs = 10_000;
/** How long a passing notice (timeshift or back to live not possible) stays. */
export const noticeMs = 5000;

const hlsMime = 'application/vnd.apple.mpegurl';

/** The window of a live or timeshift playlist, in ms of program date-time. */
export interface PlaylistWindow {
  readonly firstAt: number;
  /** Newest program date-time plus its `EXTINF`. */
  readonly edgeAt: number;
}

/** Reads the segments' `EXT-X-PROGRAM-DATE-TIME` and `EXTINF`; null without a dated segment. */
export function parseLivePlaylist(text: string): PlaylistWindow | null {
  let firstAt: number | null = null;
  let edgeAt = 0;
  let pendingAt: number | null = null;
  let pendingSeconds: number | null = null;
  for (const raw of text.split('\n')) {
    const line = raw.trim();
    if (line.startsWith('#EXT-X-PROGRAM-DATE-TIME:')) {
      pendingAt = Date.parse(line.slice('#EXT-X-PROGRAM-DATE-TIME:'.length));
    } else if (line.startsWith('#EXTINF:')) {
      pendingSeconds = Number.parseFloat(line.slice('#EXTINF:'.length));
    } else if (line !== '' && !line.startsWith('#') && pendingSeconds !== null) {
      const at: number | null = pendingAt ?? (firstAt === null ? null : edgeAt);
      if (at !== null && Number.isFinite(at)) {
        firstAt ??= at;
        edgeAt = at + pendingSeconds * 1000;
      }
      pendingAt = null;
      pendingSeconds = null;
    }
  }
  return firstAt === null ? null : { firstAt, edgeAt };
}

/** Media position of a program date-time in the loaded fragments, clamped to them; null without dated fragments. */
export function positionOf(details: LiveLevelDetails, at: number): number | null {
  const dated = details.fragments.filter((f): f is typeof f & { programDateTime: number } => f.programDateTime !== null);
  const first = dated[0];
  const last = dated[dated.length - 1];
  if (first === undefined || last === undefined) return null;
  if (at <= first.programDateTime) return first.start;
  for (const fragment of dated) {
    if (at < fragment.programDateTime + fragment.duration * 1000) return fragment.start + (at - fragment.programDateTime) / 1000;
  }
  return last.start + last.duration;
}

function endReasonOf(reason: SessionEndReason | undefined): Exclude<LiveEndReason, 'gone' | 'limit'> {
  if (reason === 'revoked' || reason === 'timeout') return 'revoked';
  if (reason === 'replaced') return 'replaced';
  return 'stopped';
}

const defaultDependencies: LiveHlsDependencies = {
  loadHls: loadLiveHls,
  createVideo: (container) => {
    const video = document.createElement('video');
    video.playsInline = true;
    // The output device chosen in the player holds on Live TV too (D155).
    void applyStoredOutput(video);
    container.append(video);
    return video;
  },
};

/** One stream the engine plays: the shared live one or a timeshift stream, with the clock of its planned time. */
interface StreamSource {
  readonly kind: 'live' | 'shift';
  readonly url: string;
  /** Planned program date-time at the local time `anchorLocal`. */
  readonly anchorAt: number;
  readonly anchorLocal: number;
}

type LoadPhase = 'loading' | 'awaitingFrame' | 'awaitingDate' | 'correcting' | 'running';

type PlaylistFetch = { readonly ok: true; readonly window: PlaylistWindow | null } | { readonly ok: false; readonly status?: number };

/** `createLiveHlsEngine` with replaceable hls.js and `<video>` (tests). */
export function liveHlsEngineFactory(deps: LiveHlsDependencies = defaultDependencies): LiveEngineFactory {
  return (play, host) => {
    if (play.live === undefined || play.live === null) throw new LiveEngineUnavailable('liveHls');
    return liveHlsEngine(play.live, host, deps);
  };
}

export const createLiveHlsEngine: LiveEngineFactory = liveHlsEngineFactory();

/** A fatal error of the shift stream while its `DELETE` ran. */
interface ShiftLeave {
  failed: boolean;
  status: number | undefined;
}

function liveHlsEngine(live: LivePlay, host: LiveEngineHost, deps: LiveHlsDependencies): LiveEngine {
  const { services, channelId } = host;
  const viewerPath = { channelId, viewerId: live.viewerId };
  const viewerUrl = `${services.baseUrl}/api/v1/live/${encodeURIComponent(channelId)}/viewers/${encodeURIComponent(live.viewerId)}`;
  const liveSource: StreamSource = { kind: 'live', url: live.url, anchorAt: Date.parse(live.serverTime), anchorLocal: Date.now() };
  const plannedAt = (source: StreamSource) => source.anchorAt + Date.now() - source.anchorLocal;
  const serverNow = () => plannedAt(liveSource);

  const video = deps.createVideo(host.container);
  let module: LiveHlsModule | undefined;
  let hls: LiveHlsLike | undefined;
  let native = false;
  let source = liveSource;
  let generation = 0;
  let phase: LoadPhase = 'loading';
  let finished = false;
  // Read through a call after an await, so the compiler does not keep the narrowing from before it.
  const isFinished = () => finished;
  let stopped = false;
  let left = false;
  let paused = false;
  /** Generation whose first `play()` waits for `canplay` or the end of the hls.js start seek; 0 = none. */
  let playPending = 0;
  let pausedAt: Date | null = null;
  /** A seek while paused that the loaded window could not take; resume runs it. */
  let pausedSeekPending = false;
  /** Set while `DELETE .../timeshift` runs: the server drops the shift playlist before it answers (CI 2026-12-05). */
  let leavingShift: ShiftLeave | null = null;
  let lastShown: Date | null = null;
  let program: ProgramView | null = null;
  let nextProgram: ProgramView | null = null;
  /** The last content program the server advanced this viewer out of (`LiveViewerAdvance`), mirrored by the loaded edge. */
  let lastContent: ProgramView | null = null;
  let programStale = false;
  let programLoading = false;
  /** Latest level details of the playing hls.js instance (live and shift streams alike). */
  let latest: LiveLevelDetails | null = null;
  /** Set by a user seek behind the live position in the live stream, cleared by going live. */
  let userBehind = false;
  let lastState: LiveEngineState | null = null;
  let lastBehind = 0;
  let investigating = false;
  let stallTime = -1;
  let stallSince = Date.now();
  let notice: HTMLElement | null = null;
  let noticeTimer: number | null = null;
  let ticker: number | null = null;
  let progressTimer: number | null = null;

  const nativeStart = (): number | null => {
    const start = video.getStartDate?.().getTime();
    return start === undefined || !Number.isFinite(start) ? null : start;
  };
  const shown = (): Date | null => {
    if (hls !== undefined) return hls.playingDate;
    if (!native) return null;
    const start = nativeStart();
    return start === null ? null : new Date(start + video.currentTime * 1000);
  };
  const reportAt = (): Date => {
    const now = shown();
    if (now !== null) lastShown = now;
    return lastShown ?? new Date(plannedAt(source));
  };
  const behindLive = () => {
    const now = shown();
    return now === null ? 0 : serverNow() - now.getTime();
  };
  const streamState = (): LiveEngineState => (source.kind === 'shift' || userBehind ? 'timeshift' : 'playing');

  const seekWaiters = new Set<() => void>();
  const wakeSeekers = () => {
    const waiting = [...seekWaiters];
    seekWaiters.clear();
    for (const wake of waiting) wake();
  };
  const nextWake = () =>
    new Promise<void>((resolve) => {
      seekWaiters.add(resolve);
    });

  const emit = (state: LiveEngineState) => {
    lastState = state;
    lastBehind = behindLive();
    host.onState(state, lastBehind);
    wakeSeekers();
  };

  const hideNotice = () => {
    if (noticeTimer !== null) window.clearTimeout(noticeTimer);
    noticeTimer = null;
    notice?.remove();
    notice = null;
  };
  const showNotice = (key: 'timeshiftStarting' | 'timeshiftUnavailable' | 'backToLiveUnavailable' | 'seekUnavailable', passing: boolean) => {
    hideNotice();
    const element = document.createElement('p');
    element.className = 'livetv-live-notice';
    element.setAttribute('role', 'status');
    element.textContent = i18n.t(`livetvPlayer.live.${key}`);
    host.container.append(element);
    notice = element;
    if (passing) noticeTimer = window.setTimeout(hideNotice, noticeMs);
  };

  const teardownMedia = () => {
    hls?.destroy();
    hls = undefined;
    if (native) {
      video.removeAttribute('src');
      video.load();
    }
    native = false;
  };
  const clearTimers = () => {
    if (ticker !== null) window.clearInterval(ticker);
    if (progressTimer !== null) window.clearInterval(progressTimer);
    ticker = null;
    progressTimer = null;
  };
  const finish = () => {
    finished = true;
    clearTimers();
    teardownMedia();
    hideNotice();
    wakeSeekers();
  };
  const end = (reason: LiveEndReason) => {
    if (finished) return;
    finish();
    host.onEnded(reason);
  };
  const fail = (code: string) => {
    if (finished) return;
    finish();
    host.onError(code);
  };

  /** Program date-time span of what the playing stream has loaded: hls.js level details or the native seekable range. */
  const loadedWindow = (): PlaylistWindow | null => {
    if (hls !== undefined) {
      const dated = (latest?.fragments ?? []).filter((f): f is LiveFragment & { programDateTime: number } => f.programDateTime !== null);
      const first = dated[0];
      const last = dated[dated.length - 1];
      if (first === undefined || last === undefined) return null;
      return { firstAt: first.programDateTime, edgeAt: last.programDateTime + last.duration * 1000 };
    }
    const start = native ? nativeStart() : null;
    const seekable = video.seekable;
    if (start === null || seekable === undefined || seekable.length === 0) return null;
    return { firstAt: start + seekable.start(0) * 1000, edgeAt: start + seekable.end(seekable.length - 1) * 1000 };
  };
  /** Media position of a program date-time in the playing stream. */
  const positionAt = (at: number): number | null => {
    if (hls !== undefined) return latest === null ? null : positionOf(latest, at);
    const start = native ? nativeStart() : null;
    return start === null ? null : (at - start) / 1000;
  };

  // The server advances a viewer when a segment of a later program is served, so a program whose end the loaded
  // edge passed counts as left; seeks backwards never move `lastContent` back (the server compares program starts).
  const trackAdvance = () => {
    const edge = loadedWindow()?.edgeAt;
    if (edge === undefined) return;
    for (const candidate of [program, nextProgram]) {
      if (candidate?.role !== 'content' || edge <= Date.parse(candidate.endsAt)) continue;
      if (lastContent === null || Date.parse(candidate.startsAt) > Date.parse(lastContent.startsAt)) lastContent = candidate;
    }
  };

  const rangeImpossible = () => native && video.getStartDate === undefined;
  const seekRange = (): { readonly start: Date; readonly end: Date } | null => {
    if (program === null || finished) return null;
    if (rangeImpossible()) return null;
    const end = serverNow();
    const start = Math.min(Date.parse((lastContent ?? program).startsAt), end);
    return { start: new Date(start), end: new Date(end) };
  };

  const postProgress = (at: Date) =>
    services.api.POST('/api/v1/live/{channelId}/viewers/{viewerId}/progress', {
      params: { path: viewerPath },
      body: { at: at.toISOString(), paused },
    });

  /** Ends the engine for an ended session or a vanished viewer; true when it did. */
  const endBySession = (status: number, session: SessionView | undefined): boolean => {
    if (status === 200 && session?.state === 'ended') end(endReasonOf(session.endReason));
    else if (status === 404 || status === 401) end('revoked');
    else if (status === 429) end('limit');
    else return false;
    return true;
  };

  const report = async () => {
    if (finished) return;
    try {
      const result = await postProgress(reportAt());
      if (!isFinished()) endBySession(result.response.status, result.data);
    } catch {
      // The next report or a stream error decides.
    }
  };

  /** A stream failed without telling why (hls.js and Safari expose at most the status): ask the server. */
  const investigate = async () => {
    if (investigating || finished) return;
    investigating = true;
    try {
      const channel = await services.api.GET('/api/v1/channels/{id}', { params: { path: { id: channelId } } });
      if (isFinished()) return;
      if (channel.response.status === 404) {
        end('gone');
        return;
      }
      const progress = await postProgress(reportAt());
      if (isFinished()) return;
      if (!endBySession(progress.response.status, progress.data)) fail('server.unavailable');
    } catch {
      fail('server.unavailable');
    } finally {
      investigating = false;
    }
  };

  const streamFailed = (status: number | undefined) => {
    if (finished) return;
    if (status === 429) end('limit');
    else if (status === 503) fail('server.unavailable');
    else void investigate();
  };

  const fetchPlaylist = async (url: string): Promise<PlaylistFetch> => {
    try {
      const response = await services.session.fetch(new Request(imageUrl(services.baseUrl, url)));
      if (!response.ok) return { ok: false, status: response.status };
      return { ok: true, window: parseLivePlaylist(await response.text()) };
    } catch {
      return { ok: false };
    }
  };

  const completeStart = () => {
    phase = 'running';
    host.onFirstFrame(new Date());
    emit(paused ? 'paused' : streamState());
    void checkProgram();
  };

  const onFirstFrame = () => {
    const now = shown();
    // hls.js may report `playing` before it knows the fragment on screen; `timeupdate` retries.
    if (now === null && !native) {
      phase = 'awaitingDate';
      return;
    }
    phase = 'correcting';
    if (now === null) {
      completeStart();
      return;
    }
    const difference = plannedAt(source) - now.getTime();
    if (!native && Math.abs(difference) <= correctionThresholdMs) {
      completeStart();
      return;
    }
    video.currentTime = video.currentTime + difference / 1000;
  };

  const onPlaying = () => {
    if (finished) return;
    if (phase === 'awaitingFrame') onFirstFrame();
    else if (phase === 'running' && !paused) emit(streamState());
  };
  const onTimeUpdate = () => {
    if (!finished && phase === 'awaitingDate') onFirstFrame();
  };
  const playWhenSettled = () => {
    if (playPending !== generation || finished || video.seeking) return;
    playPending = 0;
    if (!paused) void playVideo(generation);
  };
  const onCanPlay = () => {
    playWhenSettled();
  };
  const onSeeked = () => {
    playWhenSettled();
    if (!finished && phase === 'correcting') completeStart();
  };
  const onWaiting = () => {
    if (!finished && phase === 'running' && !paused) emit('buffering');
  };
  const onMediaError = () => {
    if (native && !finished) void investigate();
  };

  // A refused play() (autoplay policy, aborted load) leaves the element paused: report paused at the stream's
  // position, so Resume plays it with the user's next gesture.
  const playVideo = async (gen: number): Promise<boolean> => {
    try {
      await video.play();
      return true;
    } catch (error) {
      if (gen !== generation || isFinished() || paused) return false;
      console.warn('live HLS: play() refused', (error as { name?: unknown } | null)?.name);
      paused = true;
      pausedAt = shown() ?? new Date(plannedAt(source));
      emit('paused');
      return false;
    }
  };
  const playOn = async () => {
    if (!(await playVideo(generation))) return;
    emit(streamState());
    await report();
  };

  const startHls = (hlsModule: LiveHlsModule, url: string, timing: LiveHlsTiming, gen: number) => {
    const instance = hlsModule.create(liveHlsConfig(timing, hlsModule.defaults));
    hls = instance;
    let attached = false;
    let details: LiveLevelDetails | null = null;
    let loading = false;
    // WebKit opens the media source of a reused element late; a startLoad before that starts at the live edge.
    const startWhenReady = () => {
      if (gen !== generation || loading || !attached || details === null) return;
      loading = true;
      instance.startLoad(positionOf(details, plannedAt(source)) ?? -1);
      // Linux WebKit froze when play() overlapped the start seek after the first append (E2E, 2026-12-04).
      playPending = gen;
    };
    const levelChanged = (changed: LiveLevelDetails) => {
      if (gen !== generation) return;
      latest = changed;
      trackAdvance();
    };
    instance.on('hlsMediaAttached', () => {
      attached = true;
      startWhenReady();
    });
    instance.on('hlsLevelLoaded', (_event, data) => {
      if (!loading) details = data.details;
      levelChanged(data.details);
      startWhenReady();
    });
    instance.on('hlsLevelUpdated', (_event, data) => {
      levelChanged(data.details);
    });
    instance.on('hlsError', (_event, data) => {
      if (gen !== generation || !data.fatal) return;
      if (leavingShift !== null) {
        leavingShift.failed = true;
        leavingShift.status = data.response?.code;
        return;
      }
      streamFailed(data.response?.code);
    });
    instance.attachMedia(video as unknown as HTMLMediaElement);
    instance.loadSource(url);
  };

  const startNative = (url: string) => {
    native = true;
    video.setAttribute('src', url);
    void playVideo(generation);
  };

  /**
   * Start procedure of one stream (LIVE_TV S1): pre-fetch, hls.js with the live timing, `startLoad`, one correction.
   * `startAt` replaces the source's planned position as the start and correction target; `serverNow` stays live.
   */
  const load = async (next: StreamSource, startAt?: Date) => {
    generation += 1;
    const gen = generation;
    source = startAt === undefined ? next : { ...next, anchorAt: startAt.getTime(), anchorLocal: Date.now() };
    userBehind = next.kind === 'live' && startAt !== undefined && serverNow() - startAt.getTime() > correctionThresholdMs;
    latest = null;
    programStale = true;
    phase = 'loading';
    teardownMedia();
    module ??= await deps.loadHls().catch(() => undefined);
    const useHls = module?.isSupported() === true;
    if (!useHls && video.canPlayType(hlsMime) === '') throw new LiveEngineUnavailable('liveHls');
    const fetched = await fetchPlaylist(next.url);
    if (gen !== generation || isFinished()) return;
    if (!fetched.ok) {
      streamFailed(fetched.status);
      return;
    }
    if (fetched.window === null) {
      fail('server.unavailable');
      return;
    }
    const timing: LiveHlsTiming = { aheadSeconds: (fetched.window.edgeAt - plannedAt(source)) / 1000 };
    phase = 'awaitingFrame';
    stallTime = -1;
    stallSince = Date.now();
    const url = imageUrl(services.baseUrl, next.url);
    if (useHls && module !== undefined) startHls(module, url, timing, gen);
    else startNative(url);
  };

  const checkProgram = async () => {
    const now = shown();
    if (now === null || programLoading || finished) return;
    const at = now.getTime();
    if (!programStale && program !== null && at >= Date.parse(program.startsAt) && at < Date.parse(program.endsAt)) return;
    programLoading = true;
    try {
      const result = await services.api.GET('/api/v1/channels/{id}/now', { params: { path: { id: channelId }, query: { at: now.toISOString() } } });
      if (result.data !== undefined && !isFinished()) {
        programStale = false;
        const changed = program?.id !== result.data.program.id || nextProgram?.id !== result.data.next?.id;
        program = result.data.program;
        nextProgram = result.data.next;
        trackAdvance();
        if (changed) host.onProgram({ program: result.data.program, next: result.data.next });
        wakeSeekers();
      }
    } catch {
      // Tried again on the next tick.
    } finally {
      programLoading = false;
    }
  };

  const tick = () => {
    if (finished) return;
    const now = shown();
    if (now !== null) lastShown = now;
    trackAdvance();
    void checkProgram();
    if (phase === 'running' && lastState !== null && Math.abs(behindLive() - lastBehind) > 1000) emit(lastState);
    if (!native || phase !== 'running' || paused) {
      stallSince = Date.now();
      return;
    }
    if (video.currentTime !== stallTime) {
      stallTime = video.currentTime;
      stallSince = Date.now();
    } else if (Date.now() - stallSince >= nativeStallMs) {
      void investigate();
    }
  };

  // Same pattern as `player/progress.ts` (pagehide with keepalive); that reporter is bound to `/sessions/{id}`, so the
  // duplication is accepted.
  const onPageHide = () => {
    if (finished || left) return;
    left = true;
    const body = JSON.stringify({ at: reportAt().toISOString(), paused });
    const headers = { 'Content-Type': 'application/json' };
    void services.session.fetch(new Request(`${viewerUrl}/progress`, { method: 'POST', headers, body, keepalive: true })).catch(() => undefined);
    void services.session.fetch(new Request(viewerUrl, { method: 'DELETE', keepalive: true })).catch(() => undefined);
  };
  const onPageShow = (event: Event) => {
    if ((event as PageTransitionEvent).persisted) end('revoked');
  };

  const listen = () => {
    video.addEventListener('playing', onPlaying);
    video.addEventListener('timeupdate', onTimeUpdate);
    video.addEventListener('canplay', onCanPlay);
    video.addEventListener('seeked', onSeeked);
    video.addEventListener('waiting', onWaiting);
    video.addEventListener('error', onMediaError);
    window.addEventListener('pagehide', onPageHide);
    window.addEventListener('pageshow', onPageShow);
    ticker = window.setInterval(tick, tickMs);
    progressTimer = window.setInterval(() => void report(), progressIntervalMs);
  };
  const unlisten = () => {
    video.removeEventListener('playing', onPlaying);
    video.removeEventListener('timeupdate', onTimeUpdate);
    video.removeEventListener('canplay', onCanPlay);
    video.removeEventListener('seeked', onSeeked);
    video.removeEventListener('waiting', onWaiting);
    video.removeEventListener('error', onMediaError);
    window.removeEventListener('pagehide', onPageHide);
    window.removeEventListener('pageshow', onPageShow);
  };

  const timeshiftPath = { params: { path: viewerPath } };

  /**
   * Settles once a timeshift start has its answer and the stream it picked is loaded. Back to live waits for it: the
   * server would otherwise start the timeshift after the stop, and two loads would race for the element.
   */
  let shiftDecided: Promise<void> | null = null;

  /**
   * `resume`: a refusal (429/404) goes back to the live stream. `seek`: a range refusal (404 `request.not_found`, the
   * server changed nothing) keeps the stream; any other refusal of a shifted viewer reloads live (the server restored it).
   */
  const startTimeshift = async (at: Date, purpose: 'resume' | 'seek') => {
    let decided: () => void = () => undefined;
    const pending = new Promise<void>((resolve) => {
      decided = resolve;
    });
    shiftDecided = pending;
    try {
      showNotice('timeshiftStarting', false);
      const result = await services.api.POST('/api/v1/live/{channelId}/viewers/{viewerId}/timeshift', { ...timeshiftPath, body: { at: at.toISOString() } });
      if (isFinished()) return;
      const status = result.response.status;
      const code = (result.error as { code?: unknown } | undefined)?.code;
      let loading: Promise<void>;
      if (result.data !== undefined) {
        hideNotice();
        loading = load({ kind: 'shift', url: result.data.url, anchorAt: Date.parse(result.data.startsAt), anchorLocal: Date.now() });
      } else if (purpose === 'resume' && (status === 429 || status === 404)) {
        showNotice('timeshiftUnavailable', true);
        loading = load(liveSource);
      } else if (purpose === 'resume') {
        hideNotice();
        streamFailed(status);
        return;
      } else if (source.kind === 'shift' && !(status === 404 && code === 'request.not_found')) {
        showNotice('timeshiftUnavailable', true);
        loading = load(liveSource);
      } else {
        showNotice('seekUnavailable', true);
        return;
      }
      await loading;
      decided();
      await report();
    } finally {
      decided();
      if (shiftDecided === pending) shiftDecided = null;
    }
  };

  const playAfterSeek = (resuming: boolean) => {
    if (!resuming) return;
    playPending = generation;
    playWhenSettled();
  };

  /** Ends the timeshift on the server; a fatal error of the shift stream meanwhile counts only if the server refuses. */
  const stopShift = async () => {
    const leaving: ShiftLeave = { failed: false, status: undefined };
    leavingShift = leaving;
    try {
      const result = await services.api.DELETE('/api/v1/live/{channelId}/viewers/{viewerId}/timeshift', timeshiftPath);
      return { ok: result.response.ok, status: result.response.status, leaving };
    } finally {
      leavingShift = null;
    }
  };

  /** A refused back to live: 429 keeps the timeshift with a notice unless its stream already failed. */
  const shiftStopRefused = (stop: { status: number; leaving: ShiftLeave }) => {
    if (stop.status === 429 && !stop.leaving.failed) {
      showNotice('backToLiveUnavailable', true);
      return true;
    }
    streamFailed(stop.leaving.failed ? stop.leaving.status : stop.status);
    return false;
  };

  /** Back to the live position: in place in the live stream, else stop the timeshift and reload live. */
  const goLiveNow = async (resuming: boolean) => {
    if (shiftDecided !== null) await shiftDecided;
    if (isFinished()) return;
    if (source.kind === 'shift') {
      const stop = await stopShift();
      if (isFinished()) return;
      if (stop.ok) {
        hideNotice();
        paused = false;
        pausedSeekPending = false;
        await load(liveSource);
        await report();
      } else if (shiftStopRefused(stop) && resuming) {
        await playOn();
      }
      return;
    }
    if (!userBehind && !paused) {
      if (resuming) await playOn();
      return;
    }
    const position = positionAt(serverNow());
    if (position !== null) video.currentTime = position;
    userBehind = false;
    programStale = true;
    const wasPaused = paused;
    paused = false;
    pausedSeekPending = false;
    playAfterSeek(resuming || wasPaused);
    emit('playing');
    await report();
  };

  const seekInPlace = (at: number, resuming: boolean) => {
    const position = positionAt(at);
    if (position !== null) video.currentTime = position;
    if (source.kind === 'live') userBehind = serverNow() - at > correctionThresholdMs;
    programStale = true;
    playAfterSeek(resuming);
    emit(streamState());
  };

  /** From a shift stream past its edge: back to the live stream at the target when its window holds it, else a new shift. */
  const leaveShiftTo = async (at: number) => {
    const liveWindow = await fetchPlaylist(liveSource.url);
    if (isFinished()) return;
    if (!liveWindow.ok || liveWindow.window === null || at < liveWindow.window.firstAt) {
      await startTimeshift(new Date(at), 'seek');
      return;
    }
    const stop = await stopShift();
    if (isFinished()) return;
    if (stop.ok) {
      hideNotice();
      await load(liveSource, new Date(at));
      await report();
    } else {
      shiftStopRefused(stop);
    }
  };

  /** The seek procedure (plan `unified-player` T2.3): in place, a timeshift start, back to live or a live load at the target. */
  const seekNow = async (target: Date, resuming: boolean) => {
    const range = seekRange();
    if (range === null) {
      if (resuming) await playOn();
      return;
    }
    const at = Math.min(Math.max(target.getTime(), range.start.getTime()), range.end.getTime());
    if (range.end.getTime() - at <= correctionThresholdMs) {
      await goLiveNow(resuming);
      return;
    }
    const fetched = await fetchPlaylist(source.url);
    if (isFinished()) return;
    if (!fetched.ok) {
      streamFailed(fetched.status);
      return;
    }
    const playing = fetched.window;
    if (playing !== null && at >= playing.firstAt && (at < playing.edgeAt || source.kind === 'live')) {
      seekInPlace(at, resuming);
      await report();
      return;
    }
    const gen = generation;
    if (playing === null || at < playing.firstAt) await startTimeshift(new Date(at), 'seek');
    else await leaveShiftTo(at);
    if (resuming && gen === generation && !isFinished()) await playOn();
  };

  const pausedSeek = (target: Date) => {
    const range = seekRange();
    if (range === null) return;
    const at = Math.min(Math.max(target.getTime(), range.start.getTime()), range.end.getTime());
    pausedAt = new Date(at);
    const loaded = loadedWindow();
    const position = loaded !== null && at >= loaded.firstAt && at < loaded.edgeAt ? positionAt(at) : null;
    pausedSeekPending = position === null;
    if (position !== null) {
      video.currentTime = position;
      if (source.kind === 'live') userBehind = serverNow() - at > correctionThresholdMs;
      programStale = true;
    }
    emit('paused');
  };

  let pendingTarget: Date | 'live' | null = null;
  let seekRunning = false;
  let seeksDone: Promise<void> = Promise.resolve();
  const startSettled = () => paused || rangeImpossible() || (phase === 'running' && shiftDecided === null && program !== null);
  /** One seek at a time; only the latest pending target runs after it; a seek waits for a start to settle. */
  const runSeeks = async () => {
    try {
      while (pendingTarget !== null && !isFinished()) {
        const target = pendingTarget;
        if (target !== 'live' && !startSettled()) {
          await (shiftDecided === null ? nextWake() : Promise.race([shiftDecided, nextWake()]));
          continue;
        }
        pendingTarget = null;
        if (target === 'live') await goLiveNow(false);
        else if (paused) pausedSeek(target);
        else await seekNow(target, false);
      }
    } finally {
      seekRunning = false;
    }
  };
  const enqueue = (target: Date | 'live'): Promise<void> => {
    pendingTarget = target;
    wakeSeekers();
    if (!seekRunning) {
      seekRunning = true;
      seeksDone = runSeeks();
    }
    return seeksDone;
  };

  return {
    canGoLive: true,
    canSeek: true,
    async start() {
      listen();
      await load(liveSource);
    },
    async stop() {
      if (stopped) return;
      stopped = true;
      const wasFinished = finished;
      const at = reportAt();
      unlisten();
      finish();
      video.remove();
      if (left) return;
      left = true;
      try {
        if (!wasFinished) await postProgress(at);
        await services.api.DELETE('/api/v1/live/{channelId}/viewers/{viewerId}', { params: { path: viewerPath } });
      } catch {
        // The server's idle sweep ends the viewer.
      }
    },
    pause() {
      if (finished || paused) return;
      pausedAt = reportAt();
      pausedSeekPending = false;
      paused = true;
      video.pause();
      emit('paused');
      void report();
    },
    async resume() {
      if (finished || !paused) return;
      paused = false;
      const at = pausedAt;
      if (pausedSeekPending && at !== null) {
        pausedSeekPending = false;
        await seekNow(at, true);
        return;
      }
      const fetched = await fetchPlaylist(source.url);
      if (isFinished()) return;
      if (!fetched.ok) {
        streamFailed(fetched.status);
        return;
      }
      if (at === null || fetched.window === null || at.getTime() >= fetched.window.firstAt) {
        await playOn();
        return;
      }
      await startTimeshift(at, 'resume');
    },
    goLive: () => enqueue('live'),
    setMuted(muted) {
      video.muted = muted;
    },
    setVolume(volume) {
      const clamped = Math.min(1, Math.max(0, volume));
      video.volume = clamped;
      video.muted = clamped === 0;
    },
    seekRange,
    seekTo: (at) => enqueue(at),
    pictureInPictureElement: () => (video instanceof HTMLVideoElement ? video : null),
    shownAt: shown,
  };
}
