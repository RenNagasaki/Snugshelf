import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError, toProblem } from '../api/problem';
import { useServices, type AppServices } from '../app/context';
import { LiveChrome } from '../livetv-player/LiveChrome';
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
import { createStitchEngine } from '../livetv-player/stitch';
import { detectDeviceProfile, type DeviceProfile } from '../player/deviceProfile';
import { PageHeader } from '../ui/blocks';
import { useErrorText } from '../ui/forms';
import '../livetv-player/page.css';

/**
 * Live TV player (M6 wave 0d): `POST /channels/{id}/play`, the engine of the response mode (`engine.ts`), the generic
 * controls of both modes and the measurement attributes of the exit criterion (`web/e2e/livetv.ts`).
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
  readonly engine: (engine: LiveEngine) => void;
  readonly engineState: (state: LiveEngineState) => void;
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

    const host: LiveEngineHost = {
      container,
      channelId: context.channelId,
      services: context.services,
      playRequest: context.playRequest,
      onProgram: (state) => {
        if (!disposed) target.program(state);
      },
      onState: (state) => {
        if (!disposed) target.engineState(state);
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
  const services = useServices();
  const containerRef = useRef<HTMLDivElement>(null);
  const replayedRef = useRef(false);
  const [page, setPage] = useState<PageState>({ kind: 'loading' });
  const [engine, setEngine] = useState<LiveEngine | null>(null);
  const [engineState, setEngineState] = useState<LiveEngineState>('starting');
  const [program, setProgram] = useState<LiveProgramState | null>(null);
  const [measurement, setMeasurement] = useState<Measurement | null>(null);
  const [pausing, setPausing] = useState(false);
  const [round, setRound] = useState(0);

  /** Starts the next round (retry, re-play after `revoked`) from the initial state. */
  const restart = useCallback(() => {
    setPage({ kind: 'loading' });
    setEngine(null);
    setEngineState('starting');
    setProgram(null);
    setMeasurement(null);
    setPausing(false);
    setRound((n) => n + 1);
  }, []);

  // One round per value of `round`: the first play, a retry, or the one re-play after `revoked`.
  useEffect(() => {
    const container = containerRef.current;
    if (container === null) return;
    const body: ChannelPlayRequest = { deviceProfile: deviceProfile(), uiLanguage: i18n.language };
    const request = () => services.api.POST('/api/v1/channels/{id}/play', { params: { path: { id } }, body });
    return tuneIn(request, engines, container, { channelId: id, services, playRequest: body }, {
      page: setPage,
      engine: setEngine,
      engineState: (state) => {
        setEngineState(state);
        setPausing(false);
      },
      program: setProgram,
      measurement: setMeasurement,
      replay: () => {
        if (replayedRef.current) return false;
        replayedRef.current = true;
        restart();
        return true;
      },
    });
  }, [deviceProfile, engines, i18n, id, restart, round, services]);

  const pause = () => {
    if (engine === null) return;
    if (engine.canGoLive) setPausing(true);
    engine.pause();
  };

  const playing = page.kind === 'playing';
  return (
    <section
      className="livetv-player"
      data-channel-id={id}
      data-page-state={page.kind}
      data-engine-state={playing ? engineState : undefined}
      data-shown-at={iso(measurement?.shownAt)}
      data-sampled-at={iso(measurement?.sampledAt)}
      data-first-frame-at={iso(measurement?.firstFrameAt)}
      data-play-requested-at={iso(measurement?.playRequestedAt)}
    >
      <PageHeader title={t('livetvPlayer.title')} />
      <div ref={containerRef} className="livetv-player-stage" hidden={!playing} />
      {playing && <LiveChrome state={program} channelId={id} engine={engine} engineState={engineState} />}
      {playing && engine !== null && controlStates.has(engineState) && (
        <div className="livetv-player-controls" role="group" aria-label={t('livetvPlayer.controls.label')}>
          {engineState === 'paused' ? (
            <button type="button" onClick={() => void engine.resume()}>
              {t('livetvPlayer.controls.resume')}
            </button>
          ) : (
            <button type="button" onClick={pause}>
              {t('livetvPlayer.controls.pause')}
            </button>
          )}
          {engineState === 'timeshift' && engine.canGoLive && (
            <button type="button" onClick={() => void engine.goLive()}>
              {t('livetvPlayer.live.backToLive')}
            </button>
          )}
        </div>
      )}
      {playing && pausing && (
        <p className="notice" role="status">
          {t('livetvPlayer.live.timeshiftStarting')}
        </p>
      )}
      <PageNotice page={page} onRetry={restart} />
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
