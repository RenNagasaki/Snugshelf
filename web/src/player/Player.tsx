import { useCallback, useEffect, useRef, useState, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap, type ApiClient } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServerEvent, useServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { ServerEvent } from '../events/sse';
import { ErrorText } from '../ui/forms';
import { ticksPerSecond } from '../ui/format';
import { imageUrl, type ItemDetail } from '../ui/items';
import { useMe } from '../ui/me';
import { useSystemInfo } from '../ui/system';
import { detectDeviceProfile } from './deviceProfile';
import { loadHls as defaultLoadHls, type HlsLoader } from './hls';
import { createMediaEngine, type MediaElementLike, type MediaEngine } from './mediaEngine';
import { PlaybackMachine, type DecideInput, type DecideResponse, type PlayerView } from './playbackMachine';
import { secondsToTicks, startProgressReporter } from './progress';
import { parseSessionEvent, PlaybackEventTypes } from './sessionEvents';
import { media as control, useMediaState } from './mediaState';
import { idleMs, PlayerControls, seekBy, seekStep, togglePlay, type NextTarget, type PlayerHeading } from './PlayerControls';
import { playerQualities, type MaxQuality } from './quality';
import { QualityMenu } from './QualityMenu';
import { TrackMenu, type TrackChange } from './TrackMenu';
import { useViewMode } from './viewMode';
import './player.css';

type DecideRequest = components['schemas']['DecideRequest'];

/** Body für `POST /playback/decide` (Profil nur über `detectDeviceProfile()`, D84; `exactOptionalPropertyTypes`). */
export function decideBody(itemId: string, uiLanguage: string, input: DecideInput): DecideRequest {
  return {
    itemId,
    deviceProfile: input.maxResolution === undefined ? detectDeviceProfile() : { ...detectDeviceProfile(), maxResolution: input.maxResolution },
    uiLanguage,
    subtitleOff: input.subtitleOff ?? false,
    ...(input.sessionId === undefined ? {} : { sessionId: input.sessionId }),
    ...(input.positionTicks === undefined ? {} : { positionTicks: input.positionTicks }),
    ...(input.audioStreamId === undefined ? {} : { audioStreamId: input.audioStreamId }),
    ...(input.subtitleStreamId === undefined ? {} : { subtitleStreamId: input.subtitleStreamId }),
  };
}

interface Wiring {
  readonly api: ApiClient;
  readonly session: AuthSession;
  readonly baseUrl: string;
  readonly itemId: string;
  readonly uiLanguage: () => string;
  readonly video: HTMLVideoElement & MediaElementLike;
  readonly stallSeconds: number;
  readonly loadHls: HlsLoader;
  readonly onView: (view: PlayerView) => void;
}

/** Verdrahtet Engine, Automat und Progress-Reporter für eine Seite des Players (ohne React, für den Effekt). */
export function wirePlayer(w: Wiring): { readonly machine: PlaybackMachine; readonly engine: MediaEngine; readonly dispose: () => void } {
  const { api, video } = w;
  const position = () => secondsToTicks(video.currentTime);
  const machine: PlaybackMachine = new PlaybackMachine({
    decide: async (input) => unwrap(await api.POST('/api/v1/playback/decide', { body: decideBody(w.itemId, w.uiLanguage(), input) })),
    getSession: async (id) => {
      const result = await api.GET('/api/v1/sessions/{id}', { params: { path: { id } } });
      return result.response.status === 404 ? null : unwrap(result);
    },
    stopSession: async (id) => {
      await api.DELETE('/api/v1/sessions/{id}', { params: { path: { id } } });
    },
    load: (decision, startTicks) => engine.load({ url: imageUrl(w.baseUrl, decision.streamUrl), mode: decision.mode }, startTicks / ticksPerSecond),
    position,
    startReporter: (sessionId, handlers) =>
      startProgressReporter({
        fetch: w.session.fetch,
        baseUrl: w.baseUrl,
        sessionId,
        source: { positionTicks: position, paused: () => video.paused },
        onSession: handlers.onSession,
        onError: handlers.onError,
      }),
    onView: w.onView,
  });
  const engine = createMediaEngine({
    video,
    loadHls: w.loadHls,
    stallSeconds: w.stallSeconds,
    onFailure: (failure) => { machine.fail(failure); },
    onProgress: () => { machine.progressed(); },
  });
  const report = () => {
    machine.report();
  };
  video.addEventListener('pause', report);
  video.addEventListener('seeked', report);
  return {
    machine,
    engine,
    dispose: () => {
      video.removeEventListener('pause', report);
      video.removeEventListener('seeked', report);
      engine.destroy();
    },
  };
}

/** Text-Untertitel als `<track>`: die gewählte zeigen, die anderen aus (bei `subtitleBurned` keine). */
function applySubtitleModes(video: HTMLVideoElement, decision: DecideResponse | undefined) {
  const chosen = decision?.subtitleBurned === true ? null : (decision?.subtitleStreamId ?? null);
  for (const element of video.querySelectorAll('track')) {
    const track = element.track as TextTrack | undefined;
    if (track !== undefined) track.mode = element.dataset.streamId === chosen ? 'showing' : 'disabled';
  }
}

function PlayerStatus({ view, onRetry }: { readonly view: PlayerView; readonly onRetry: () => void }) {
  const { t } = useTranslation();
  switch (view.kind) {
    case 'starting':
    case 'recovering':
      return <p role="status">{t(`player.status.${view.kind}`)}</p>;
    case 'waiting':
      return <p role="status">{t('player.status.waiting', { seconds: Math.round(view.delayMs / 1000) })}</p>;
    case 'playing':
      return null;
    case 'signIn':
      return <p role="alert">{t('player.messages.revoked')}</p>;
    case 'failed':
      return <ErrorText error={view.error} />;
    case 'message':
      return (
        <div className="player-message">
          <p role="alert">{t(`player.messages.${view.message}`)}</p>
          {view.canRetry && (
            <button type="button" onClick={onRetry}>
              {t('player.retry')}
            </button>
          )}
        </div>
      );
  }
}

interface PlayerProps {
  readonly item: ItemDetail;
  readonly heading: PlayerHeading;
  readonly next?: NextTarget | null;
  readonly loadHls?: HlsLoader;
  readonly onEnded?: () => void;
}

/**
 * Der Player auf `/play/$id` (M3 Welle 2, `m3-player-web`): `decide` mit Geräteprofil, UI-Sprache und Position, dann
 * Direct Play oder HLS (`MediaEngine`), Ablauf D35 (`PlaybackMachine`), Spurwechsel (`TrackMenu`), Qualität nur für diese Wiedergabe (`QualityMenu`). Kein `loop`, nicht
 * stumm, kein `navigator.wakeLock` (PLAYBACK „Progress im Pausenzustand“ Folge 1). Wartet auf `stallSeconds` aus
 * `/system/info` (ohne Antwort 10). Bedienung über `PlayerControls` statt `controls`, Ansichten Seite, Browser-Vollbild
 * und Vollbild über `useViewMode`.
 */
export function Player({ item, heading, next = null, loadHls = defaultLoadHls, onEnded }: PlayerProps) {
  const { t } = useTranslation();
  const info = useSystemInfo();
  if (info.isPending) return <p role="status">{t('player.status.starting')}</p>;
  const stallSeconds = Number(info.data?.stallSeconds ?? 10) || 10;
  return <PlayerCore item={item} heading={heading} next={next} loadHls={loadHls} stallSeconds={stallSeconds} onEnded={onEnded} />;
}

interface CoreProps {
  readonly item: ItemDetail;
  readonly heading: PlayerHeading;
  readonly next: NextTarget | null;
  readonly loadHls: HlsLoader;
  readonly stallSeconds: number;
  readonly onEnded: (() => void) | undefined;
}

/** Auf diesen Elementen behalten Leertaste und Pfeile ihre eigene Bedeutung. */
const ownKeys = new Set(['INPUT', 'SELECT', 'TEXTAREA', 'BUTTON', 'A']);

function PlayerCore({ item, heading, next, loadHls, stallSeconds, onEnded }: CoreProps) {
  const { t, i18n } = useTranslation();
  const { api, session, baseUrl } = useServices();
  const videoRef = useRef<HTMLVideoElement>(null);
  const stageRef = useRef<HTMLDivElement>(null);
  const machineRef = useRef<PlaybackMachine | null>(null);
  const languageRef = useRef(i18n.language);
  const idleTimer = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  const [view, setView] = useState<PlayerView>({ kind: 'starting' });
  const [decision, setDecision] = useState<DecideResponse | undefined>(undefined);
  const [active, setActive] = useState(true);
  const [quality, setQuality] = useState<MaxQuality | null>(null);
  const qualities = playerQualities(useMe().data?.playbackPrefs?.maxQuality);
  const currentQuality = quality ?? qualities[0] ?? 'original';
  const media = useMediaState(videoRef, Number(item.runtimeSeconds ?? 0) || 0);
  const { mode, setMode } = useViewMode(stageRef, videoRef);
  const itemId = item.id;
  // Unvollständige DTOs in Tests: `userState` kann fehlen.
  const [resume] = useState(() => Number((item as Partial<ItemDetail>).userState?.positionTicks ?? 0));

  useEffect(() => {
    languageRef.current = i18n.language;
  }, [i18n.language]);

  useEffect(() => {
    const video = videoRef.current;
    if (video === null) return;
    const wired = wirePlayer({
      api,
      session,
      baseUrl,
      itemId,
      uiLanguage: () => languageRef.current,
      video,
      stallSeconds,
      loadHls,
      onView: (nextView) => {
        setView(nextView);
        if (nextView.kind === 'playing') setDecision(nextView.decision);
      },
    });
    machineRef.current = wired.machine;
    void wired.machine.start(resume);
    return () => {
      machineRef.current = null;
      void wired.machine.leave();
      wired.dispose();
    };
  }, [api, session, baseUrl, itemId, stallSeconds, loadHls, resume]);

  useEffect(() => {
    if (videoRef.current !== null) applySubtitleModes(videoRef.current, decision);
  }, [decision]);

  // Revoked: Refresh versuchen; scheitert er, meldet die Sitzung ab und `RequireAuth` geht zur Anmeldung.
  useEffect(() => {
    if (view.kind === 'signIn') void session.refresh().catch(() => false);
  }, [view.kind, session]);

  useEffect(
    () => () => {
      clearTimeout(idleTimer.current);
    },
    [],
  );

  useServerEvent(
    PlaybackEventTypes.session,
    useCallback((event: ServerEvent) => {
      const data = parseSessionEvent(event);
      if (data?.state === 'ended') machineRef.current?.ended(data.sessionId, data.endReason);
    }, []),
  );

  const changeTracks = useCallback(async (change: TrackChange) => {
    await machineRef.current?.changeTracks(change);
  }, []);
  const changeQuality = useCallback(async (next: MaxQuality) => {
    const machine = machineRef.current;
    try {
      await machine?.changeQuality(next === 'original' ? null : next);
    } finally {
      // Die Anzeige folgt dem Automaten: nach abgelehntem `decide` die alte Stufe, nach einem Ladefehler die neue.
      setQuality((machine?.quality ?? null) as MaxQuality | null);
    }
  }, []);
  const retry = useCallback(() => {
    void machineRef.current?.retry();
  }, []);

  const wake = () => {
    setActive(true);
    clearTimeout(idleTimer.current);
    idleTimer.current = setTimeout(() => {
      setActive(false);
    }, idleMs);
  };

  const toggleFullscreen = () => {
    setMode(mode === 'fullscreen' ? 'page' : 'fullscreen');
  };

  const onKeyDown = (e: KeyboardEvent<HTMLDivElement>) => {
    wake();
    if (e.altKey || e.ctrlKey || e.metaKey) return;
    if (e.key === 'Escape' && mode === 'window') {
      setMode('page');
      return;
    }
    if (e.target instanceof HTMLElement && ownKeys.has(e.target.tagName)) return;
    const video = videoRef.current;
    switch (e.key) {
      case ' ':
      case 'k':
        togglePlay(video);
        break;
      case 'ArrowLeft':
        seekBy(video, -seekStep, media.duration);
        break;
      case 'ArrowRight':
        seekBy(video, seekStep, media.duration);
        break;
      case 'm':
        control.toggleMute(video);
        break;
      case 'f':
        toggleFullscreen();
        break;
      default:
        return;
    }
    e.preventDefault();
  };

  return (
    <div className="player">
      <div
        ref={stageRef}
        className={`player-stage player-stage--${mode}`}
        role="region"
        aria-label={t('player.region', { title: item.title })}
        tabIndex={-1}
        onKeyDown={onKeyDown}
        onPointerMove={wake}
        onFocus={wake}
      >
        <video
          ref={videoRef}
          className="player-video"
          playsInline
          preload="auto"
          aria-label={t('player.video', { title: item.title })}
          onEnded={onEnded}
          onClick={() => {
            togglePlay(videoRef.current);
          }}
          onDoubleClick={toggleFullscreen}
        >
          {decision?.subtitles.map((s) => (
            <track
              key={s.streamId}
              kind="subtitles"
              src={imageUrl(baseUrl, s.url)}
              data-stream-id={s.streamId}
              {...(s.language == null || s.language === '' ? {} : { srcLang: s.language })}
              label={decision.subtitleTracks.find((o) => o.streamId === s.streamId)?.title ?? s.language ?? t('player.tracks.unknownLanguage')}
              default={s.streamId === decision.subtitleStreamId && !decision.subtitleBurned}
            />
          ))}
        </video>
        <PlayerControls
          video={videoRef}
          media={media}
          heading={heading}
          mode={mode}
          onMode={setMode}
          next={next}
          active={active}
          tracks={decision === undefined ? null : <TrackMenu decision={decision} onChange={changeTracks} />}
          quality={
            decision === undefined
              ? null
              : {
                  label: t(`player.quality.levels.${currentQuality}`),
                  menu: <QualityMenu qualities={qualities} value={currentQuality} onChange={changeQuality} />,
                }
          }
        />
        {view.kind !== 'playing' && (
          <div className="player-status">
            <PlayerStatus view={view} onRetry={retry} />
          </div>
        )}
      </div>
      {decision !== undefined && (
        <p className="player-mode">
          {t('player.mode', { mode: t(`player.modes.${decision.mode}`) })}
          {decision.reasons.length > 0 && ` (${decision.reasons.map((r) => t(`playback.reasons.${r}`, { defaultValue: r })).join(', ')})`}
        </p>
      )}
    </div>
  );
}
