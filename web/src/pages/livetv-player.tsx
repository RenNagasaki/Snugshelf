import { useNavigate } from '@tanstack/react-router';
import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, type RefObject } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError, toProblem } from '../api/problem';
import { useServices, type AppServices } from '../app/context';
import { formatTime } from '../livetv/time';
import { LiveChrome, useLiveChannel, useNeighbourChannels, type ChannelSummary } from '../livetv-player/LiveChrome';
import {
  LiveEngineUnavailable,
  type ChannelPlayRequest,
  type ChannelPlayResponse,
  type LiveEndReason,
  type LiveEngine,
  type LiveEngineFactory,
  type LiveEngineHost,
  type LiveEngineState,
  type LiveProgramState,
  type LiveTvPlayback,
} from '../livetv-player/engine';
import { createLiveHlsEngine } from '../livetv-player/liveHls';
import { useLiveTransport } from '../livetv-player/liveTransport';
import { useProgramsQueue } from '../livetv-player/programsQueue';
import { programTitle } from '../livetv-player/programTitle';
import { createStitchEngine } from '../livetv-player/stitch';
import { detectDeviceProfile, type DeviceProfile } from '../player/deviceProfile';
import { controlIcons, IconButton, PlayerControls, PlayerTopBar, useStageControls, ViewModeGroup } from '../player/PlayerControls';
import { QueuePanel, useQueueCard } from '../player/queue';
import type { SubtitlePlacement } from '../player/subtitles';
import { useViewMode, type ViewMode } from '../player/viewMode';
import { useErrorText } from '../ui/forms';
import '../player/player.css';
import '../ui/media.css';
import '../livetv-player/page.css';

/**
 * Live TV player (M6 wave 0d, unified with `/play/$id` by plan `unified-player`, D141): `POST /channels/{id}/play`, the
 * engine of the response mode (`engine.ts`), the shared stage and controls of the normal player with a live transport,
 * the programs list and the measurement attributes of the exit criterion (`web/e2e/livetv.ts`). The stage stays mounted
 * across channel changes; each channel (and each retry or replay) is one keyed `LiveRound`.
 */
export type LiveEngines = Readonly<Record<LiveTvPlayback, LiveEngineFactory>>;

export const liveEngines: LiveEngines = { clientStitching: createStitchEngine, liveHls: createLiveHlsEngine };

/** Interval of the measurement samples (`data-shown-at`, `data-sampled-at`). */
export const sampleIntervalMs = 250;

export type PageState =
  | { readonly kind: 'loading' }
  | { readonly kind: 'playing' }
  | { readonly kind: 'unavailable' }
  | { readonly kind: 'gone' }
  | { readonly kind: 'pending'; readonly code: string }
  | { readonly kind: 'limit'; readonly code: string }
  | { readonly kind: 'bitrate'; readonly code: string }
  | { readonly kind: 'ended'; readonly reason: Exclude<LiveEndReason, 'gone'> }
  | { readonly kind: 'failed'; readonly error: unknown };

const limitCodes: ReadonlySet<string> = new Set(['playback.limit_reached', 'livetv.capacity']);

/** Page state of a refused play request, by HTTP status: 503 is matched by status, not by a generated type. */
export function refusedState(status: number, error: unknown): PageState {
  const problem = toProblem(status, error);
  if (status === 501) return { kind: 'unavailable' };
  if (status === 404) return { kind: 'gone' };
  if (status === 503) return { kind: 'pending', code: problem.code };
  if (status === 429 && limitCodes.has(problem.code)) return { kind: 'limit', code: problem.code };
  if (status === 409 && problem.code === 'livetv.bitrate_limit') return { kind: 'bitrate', code: problem.code };
  return { kind: 'failed', error: new ApiError(problem) };
}

function serverTimeOf(play: ChannelPlayResponse): string | undefined {
  return play.live?.serverTime ?? play.stitch?.now.serverTime;
}

interface Measurement {
  readonly shownAt: number | null;
  readonly sampledAt: number;
  readonly firstFrameAt: number;
  readonly playRequestedAt: number;
}

interface PlayResult {
  readonly data?: ChannelPlayResponse;
  readonly error?: unknown;
  readonly response: Response;
}

/** What the page hands every engine of a round besides the container and the callbacks. */
interface TuneContext {
  readonly channelId: string;
  readonly services: AppServices;
  readonly playRequest: ChannelPlayRequest;
}

interface TuneTarget {
  readonly page: (state: PageState) => void;
  /** Offset of the server clock from the play answer (`serverNow = Date.now() + offsetMs`). */
  readonly clock: (offsetMs: number) => void;
  readonly engine: (engine: LiveEngine) => void;
  readonly engineState: (state: LiveEngineState, behindLiveMs: number) => void;
  readonly program: (state: LiveProgramState) => void;
  readonly measurement: (measurement: Measurement) => void;
  /** `revoked` of the engine: true when the page plays again instead of ending. */
  readonly replay: () => boolean;
}

/**
 * One round: the play request, the engine of the response mode and the measurement samples. Returns the dispose
 * function, which stops the engine and ignores every later callback of this round.
 */
function tuneIn(
  request: () => Promise<PlayResult>,
  engines: LiveEngines,
  container: HTMLElement,
  context: TuneContext,
  target: TuneTarget,
): () => void {
  let disposed = false;
  const isDisposed = () => disposed;
  let engine: LiveEngine | null = null;
  let sampler: number | null = null;
  const stopSampling = () => {
    if (sampler !== null) window.clearInterval(sampler);
    sampler = null;
  };
  const dispose = () => {
    if (disposed) return;
    disposed = true;
    stopSampling();
    if (engine !== null) void engine.stop().catch(() => undefined);
  };

  const run = async () => {
    const playRequestedLocal = Date.now();
    let play: ChannelPlayResponse;
    try {
      const result = await request();
      if (disposed) return;
      if (!result.response.ok || result.data === undefined) {
        target.page(refusedState(result.response.status, result.error));
        return;
      }
      play = result.data;
    } catch (error) {
      if (!disposed) target.page({ kind: 'failed', error });
      return;
    }
    const serverTime = serverTimeOf(play);
    const offsetMs = serverTime === undefined ? 0 : Date.parse(serverTime) - Date.now();
    target.clock(offsetMs);

    const host: LiveEngineHost = {
      container,
      channelId: context.channelId,
      services: context.services,
      playRequest: context.playRequest,
      onProgram: (state) => {
        if (!disposed) target.program(state);
      },
      onState: (state, behindLiveMs) => {
        if (!disposed) target.engineState(state, behindLiveMs);
      },
      onFirstFrame: (at) => {
        if (disposed || sampler !== null) return;
        const firstFrameAt = at.getTime() + offsetMs;
        const playRequestedAt = playRequestedLocal + offsetMs;
        const sample = () => {
          if (engine === null) return;
          target.measurement({ shownAt: engine.shownAt()?.getTime() ?? null, sampledAt: Date.now() + offsetMs, firstFrameAt, playRequestedAt });
        };
        sample();
        sampler = window.setInterval(sample, sampleIntervalMs);
      },
      onEnded: (reason) => {
        if (disposed) return;
        if (reason === 'revoked' && target.replay()) {
          dispose();
          return;
        }
        stopSampling();
        target.page(reason === 'gone' ? { kind: 'gone' } : { kind: 'ended', reason });
      },
      onError: (code) => {
        if (!disposed) target.page({ kind: 'failed', error: new ApiError({ status: 0, code }) });
      },
    };

    try {
      engine = engines[play.mode](play, host);
    } catch (error) {
      target.page(error instanceof LiveEngineUnavailable ? { kind: 'unavailable' } : { kind: 'failed', error });
      return;
    }
    target.engine(engine);
    target.page({ kind: 'playing' });
    try {
      await engine.start();
    } catch (error) {
      // `dispose` may have run while `start()` was pending (unmount, next round).
      if (isDisposed()) return;
      dispose();
      target.page(error instanceof LiveEngineUnavailable ? { kind: 'unavailable' } : { kind: 'failed', error });
    }
  };
  void run();
  return dispose;
}

const iso = (ms: number | null | undefined) => (ms === null || ms === undefined ? undefined : new Date(ms).toISOString());

const controlStates: ReadonlySet<LiveEngineState> = new Set(['playing', 'paused', 'buffering', 'timeshift']);

/** State of one round as the shell sees it; a report with another key than the current round's is ignored. */
interface RoundReport {
  readonly key: string;
  readonly page: PageState;
  readonly engine: LiveEngine | null;
  readonly engineState: LiveEngineState;
  readonly behindLiveMs: number;
  /** Counts `onState` calls: the "Starting timeshift" notice lasts until the next one. */
  readonly stateCount: number;
  readonly program: LiveProgramState | null;
  readonly measurement: Measurement | null;
  readonly offsetMs: number;
}

const initialReport = (key: string): RoundReport => ({
  key,
  page: { kind: 'loading' },
  engine: null,
  engineState: 'starting',
  behindLiveMs: 0,
  stateCount: 0,
  program: null,
  measurement: null,
  offsetMs: 0,
});

interface LiveRoundProps {
  readonly roundKey: string;
  readonly channelId: string;
  readonly engines: LiveEngines;
  readonly deviceProfile: () => DeviceProfile;
  readonly replay: () => boolean;
  readonly onReport: (report: RoundReport) => void;
  readonly onPictureClick: () => void;
  readonly onPictureDoubleClick: () => void;
  readonly hovered: boolean;
  readonly showToken: number;
  readonly autoMuted: boolean;
  readonly placement: SubtitlePlacement;
}

/** One play round of one channel: the engine mount, the round state and the live chrome. Keyed by the shell. */
function LiveRound({ roundKey, channelId, engines, deviceProfile, replay, onReport, onPictureClick, onPictureDoubleClick, hovered, showToken, autoMuted, placement }: LiveRoundProps) {
  const { i18n } = useTranslation();
  const services = useServices();
  const containerRef = useRef<HTMLDivElement>(null);
  const [report, setReport] = useState(() => initialReport(roundKey));

  useEffect(() => {
    const container = containerRef.current;
    if (container === null) return;
    const body: ChannelPlayRequest = { deviceProfile: deviceProfile(), uiLanguage: i18n.language };
    const request = () => services.api.POST('/api/v1/channels/{id}/play', { params: { path: { id: channelId } }, body });
    const patch = (next: Partial<RoundReport>) => {
      setReport((r) => ({ ...r, ...next }));
    };
    return tuneIn(request, engines, container, { channelId, services, playRequest: body }, {
      page: (page) => {
        patch({ page });
      },
      clock: (offsetMs) => {
        patch({ offsetMs });
      },
      engine: (engine) => {
        patch({ engine });
      },
      engineState: (engineState, behindLiveMs) => {
        setReport((r) => ({ ...r, engineState, behindLiveMs, stateCount: r.stateCount + 1 }));
      },
      program: (program) => {
        patch({ program });
      },
      measurement: (measurement) => {
        patch({ measurement });
      },
      replay,
    });
  }, [channelId, deviceProfile, engines, i18n, replay, services]);

  useLayoutEffect(() => {
    onReport(report);
  }, [onReport, report]);

  const playing = report.page.kind === 'playing';
  return (
    <>
      <div ref={containerRef} className="livetv-player-stage" hidden={!playing} onClick={onPictureClick} onDoubleClick={onPictureDoubleClick} />
      {playing && (
        <LiveChrome
          state={report.program}
          channelId={channelId}
          engine={report.engine}
          engineState={report.engineState}
          hovered={hovered}
          showToken={showToken}
          autoMuted={autoMuted}
          placement={placement}
        />
      )}
    </>
  );
}

/** Passes the subtitle placement of the shared controls up to the page (render prop `subtitles`). */
function PlacementSink({ placement, onPlacement }: { readonly placement: SubtitlePlacement; readonly onPlacement: (placement: SubtitlePlacement) => void }) {
  const { raised, offset } = placement;
  useLayoutEffect(() => {
    onPlacement({ raised, offset });
  }, [onPlacement, raised, offset]);
  return null;
}

/** Top bar and view group while the channel is not playing (starting, refused, ended). */
function StageBar({ title, mode, onMode, fullscreenAvailable }: { readonly title: string; readonly mode: ViewMode; readonly onMode: (mode: ViewMode) => void; readonly fullscreenAvailable: boolean }) {
  const { t } = useTranslation();
  return (
    <div className="player-overlay">
      <PlayerTopBar heading={{ title, subtitle: null, back: { to: '/livetv' }, backLabel: t('livetvPlayer.back') }} />
      <div className="player-bottom">
        <div className="player-bar">
          <span className="player-spacer" />
          <ViewModeGroup mode={mode} onMode={onMode} fullscreenAvailable={fullscreenAvailable} />
        </div>
      </div>
    </div>
  );
}

const elementFullscreen = typeof HTMLElement !== 'undefined' && typeof HTMLElement.prototype.requestFullscreen === 'function';

export function LiveTvPlayerPage({
  id,
  engines = liveEngines,
  deviceProfile = detectDeviceProfile,
}: {
  readonly id: string;
  readonly engines?: LiveEngines;
  readonly deviceProfile?: () => DeviceProfile;
}) {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const stageRef = useRef<HTMLDivElement>(null);
  const replayedFor = useRef<string | null>(null);
  const [round, setRound] = useState(0);
  const roundKey = `${id}:${String(round)}`;
  const [report, setReport] = useState<RoundReport | null>(null);
  const current = report !== null && report.key === roundKey ? report : initialReport(roundKey);
  const { page, engine, engineState, behindLiveMs, program } = current;
  const [pausing, setPausing] = useState<{ readonly key: string; readonly stateCount: number } | null>(null);
  const [queueOpen, setQueueOpen] = useState(false);
  const queueCard = useQueueCard();
  const [placement, setPlacement] = useState<SubtitlePlacement>({ raised: true, offset: 0 });
  const [pointerIn, setPointerIn] = useState(false);
  const [focusIn, setFocusIn] = useState(false);
  const [showToken, setShowToken] = useState(0);

  const restart = useCallback(() => {
    setRound((n) => n + 1);
  }, []);
  const replay = useCallback(() => {
    if (replayedFor.current === id) return false;
    replayedFor.current = id;
    restart();
    return true;
  }, [id, restart]);
  const onReport = useCallback((next: RoundReport) => {
    setReport(next);
  }, []);
  const onPlacement = useCallback((next: SubtitlePlacement) => {
    setPlacement((p) => (p.raised === next.raised && p.offset === next.offset ? p : next));
  }, []);

  const pause = () => {
    if (engine === null) return;
    if (engine.canGoLive) setPausing({ key: roundKey, stateCount: current.stateCount });
    engine.pause();
  };

  const transport = useLiveTransport(engine, engineState, behindLiveMs, program, pause);
  const pipElement: RefObject<HTMLVideoElement | null> = useMemo(
    () => ({
      get current() {
        return engine?.pictureInPictureElement() ?? null;
      },
    }),
    [engine],
  );
  const { mode, setMode } = useViewMode(stageRef, pipElement);
  const fullscreenAvailable = elementFullscreen || engine?.pictureInPictureElement() != null;

  const { up, down } = useNeighbourChannels(id);
  const tune = useCallback(
    (target: ChannelSummary | null) => {
      if (target !== null) void navigate({ to: '/livetv/$id', params: { id: target.id } });
    },
    [navigate],
  );
  const showNowNext = useCallback(() => {
    setShowToken((n) => n + 1);
  }, []);
  const extraKeys = useMemo(
    () => ({
      ArrowUp: () => {
        tune(up);
      },
      PageUp: () => {
        tune(up);
      },
      ArrowDown: () => {
        tune(down);
      },
      PageDown: () => {
        tune(down);
      },
      i: showNowNext,
    }),
    [tune, up, down, showNowNext],
  );
  const stage = useStageControls({ transport, mode, setMode, queueOpen, setQueueOpen, extraKeys });

  const offsetMs = current.offsetMs;
  const serverNow = useCallback(() => Date.now() + offsetMs, [offsetMs]);
  const programs = useProgramsQueue(id, engine, serverNow);

  const channel = useLiveChannel(id);
  const channelName = channel.data?.name ?? t('livetvPlayer.title');

  useEffect(() => {
    stageRef.current?.style.setProperty('--livetv-safe-bottom', `${String(placement.raised ? placement.offset : 0)}px`);
  }, [placement]);

  const playing = page.kind === 'playing';
  const running = playing && engine !== null && controlStates.has(engineState);
  const controlsShown = running ? placement.raised : true;
  const shownProgram = program?.program ?? null;
  const shownTitle = shownProgram === null ? null : programTitle(t, shownProgram);
  const programTime =
    shownProgram === null
      ? null
      : t('livetvPlayer.chrome.time', { start: formatTime(shownProgram.startsAt, i18n.language), end: formatTime(shownProgram.endsAt, i18n.language) });
  const live = engineState === 'playing' || engineState === 'buffering';
  const showPausing = playing && pausing !== null && pausing.key === roundKey && pausing.stateCount === current.stateCount;
  const notice = <PageNotice page={page} onRetry={restart} />;

  return (
    <section
      className="livetv-player"
      data-channel-id={id}
      data-page-state={page.kind}
      data-engine-state={playing ? engineState : undefined}
      data-shown-at={iso(current.measurement?.shownAt)}
      data-sampled-at={iso(current.measurement?.sampledAt)}
      data-first-frame-at={iso(current.measurement?.firstFrameAt)}
      data-play-requested-at={iso(current.measurement?.playRequestedAt)}
    >
      <h1 className="sr-only">{channelName}</h1>
      <div className="player-layout">
        <div className="player-column">
          <div
            ref={stageRef}
            className={`player-stage player-stage--${mode}${controlsShown ? ' is-controls-shown' : ''}`}
            role="region"
            aria-label={t('player.region', { title: channelName })}
            tabIndex={-1}
            onKeyDown={stage.onKeyDown}
            onPointerMove={stage.wake}
            onMouseEnter={() => {
              setPointerIn(true);
            }}
            onMouseLeave={() => {
              setPointerIn(false);
            }}
            onFocus={() => {
              stage.wake();
              setFocusIn(true);
            }}
            onBlur={(e) => {
              if (!(e.relatedTarget instanceof Node && e.currentTarget.contains(e.relatedTarget))) setFocusIn(false);
            }}
          >
            <LiveRound
              key={roundKey}
              roundKey={roundKey}
              channelId={id}
              engines={engines}
              deviceProfile={deviceProfile}
              replay={replay}
              onReport={onReport}
              onPictureClick={stage.onPictureClick}
              onPictureDoubleClick={stage.onPictureDoubleClick}
              hovered={pointerIn || focusIn}
              showToken={showToken}
              autoMuted={transport.autoMuted}
              placement={placement}
            />
            {running ? (
              <PlayerControls
                transport={transport}
                heading={{
                  title: shownTitle ?? channelName,
                  subtitle: programTime === null ? channelName : `${channelName} · ${programTime}`,
                  back: { to: '/livetv' },
                  backLabel: t('livetvPlayer.back'),
                  badge: live ? <span className="livetv-badge">{t('livetvPlayer.chrome.live')}</span> : undefined,
                }}
                mode={mode}
                onMode={setMode}
                fullscreenAvailable={fullscreenAvailable}
                active={stage.active}
                leading={
                  <>
                    {down !== null && (
                      <IconButton
                        label={t('livetvPlayer.controls.channelDown')}
                        d={controlIcons.channelDown}
                        onClick={() => {
                          tune(down);
                        }}
                      />
                    )}
                    {up !== null && (
                      <IconButton
                        label={t('livetvPlayer.controls.channelUp')}
                        d={controlIcons.channelUp}
                        onClick={() => {
                          tune(up);
                        }}
                      />
                    )}
                  </>
                }
                trailing={
                  <>
                    {engineState === 'timeshift' && engine.canGoLive && (
                      <button type="button" className="player-text-button" onClick={() => void engine.goLive()}>
                        <span>{t('livetvPlayer.live.backToLive')}</span>
                      </button>
                    )}
                    <IconButton label={t('livetvPlayer.controls.nowNext')} d={controlIcons.info} onClick={showNowNext} />
                  </>
                }
                tracks={null}
                quality={null}
                queue={programs}
                queueCard={queueCard}
                queueOpen={queueOpen}
                onQueueOpen={setQueueOpen}
                subtitles={(p) => <PlacementSink placement={p} onPlacement={onPlacement} />}
              />
            ) : (
              <StageBar title={channelName} mode={mode} onMode={setMode} fullscreenAvailable={fullscreenAvailable} />
            )}
            {showPausing && (
              <p className="notice livetv-player-pausing" role="status">
                {t('livetvPlayer.live.timeshiftStarting')}
              </p>
            )}
            {mode !== 'page' && page.kind !== 'playing' && <div className="livetv-player-status">{notice}</div>}
          </div>
          {mode === 'page' && notice}
          {shownTitle !== null && (
            <div className="player-details">
              <h2 className="page-title">{shownTitle}</h2>
              <p className="livetv-player-channel">{channelName}</p>
              {programTime !== null && <p className="livetv-player-time">{programTime}</p>}
            </div>
          )}
        </div>
        {mode === 'page' && <QueuePanel source={programs} variant="card" card={queueCard} />}
      </div>
    </section>
  );
}

function PageNotice({ page, onRetry }: { readonly page: PageState; readonly onRetry: () => void }) {
  const { t } = useTranslation();
  const errorText = useErrorText();
  const codeText = (code: string) => t(`errors.${code}`, { defaultValue: t('livetvPlayer.failed') });
  const retry = (
    <button type="button" onClick={onRetry}>
      {t('livetvPlayer.retry')}
    </button>
  );
  switch (page.kind) {
    case 'playing':
      return null;
    case 'loading':
      return (
        <p className="notice" role="status">
          {t('livetvPlayer.loading')}
        </p>
      );
    case 'unavailable':
      return (
        <p className="notice" role="status">
          {t('livetvPlayer.unavailable')}
        </p>
      );
    case 'gone':
      return (
        <p className="error" role="alert">
          {t('livetvPlayer.gone')}
        </p>
      );
    case 'pending':
      return (
        <div className="livetv-player-notice">
          <p className="notice" role="status">
            {t(`errors.${page.code}`, { defaultValue: t('livetvPlayer.pending') })}
          </p>
          {retry}
        </div>
      );
    case 'limit':
    case 'bitrate':
      return (
        <p className="error" role="alert">
          {codeText(page.code)}
        </p>
      );
    case 'ended':
      return (
        <p className="notice" role="status">
          {t(`livetvPlayer.ended.${page.reason}`)}
        </p>
      );
    case 'failed':
      return (
        <div className="livetv-player-notice">
          <p className="error" role="alert">
            {page.error instanceof ApiError && page.error.problem.status === 0 ? codeText(page.error.problem.code) : errorText(page.error)}
          </p>
          {retry}
        </div>
      );
  }
}
