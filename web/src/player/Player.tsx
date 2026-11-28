import { useCallback, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap, type ApiClient } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServerEvent, useServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { ServerEvent } from '../events/sse';
import { ErrorText } from '../ui/forms';
import { ticksPerSecond } from '../ui/format';
import { imageUrl, type ItemDetail } from '../ui/items';
import { useSystemInfo } from '../ui/system';
import { detectDeviceProfile } from './deviceProfile';
import { loadHls as defaultLoadHls, type HlsLoader } from './hls';
import { createMediaEngine, type MediaElementLike, type MediaEngine } from './mediaEngine';
import { PlaybackMachine, type DecideInput, type DecideResponse, type PlayerView } from './playbackMachine';
import { secondsToTicks, startProgressReporter } from './progress';
import { parseSessionEvent, PlaybackEventTypes } from './sessionEvents';
import { TrackMenu, type TrackChange } from './TrackMenu';
import './player.css';

type DecideRequest = components['schemas']['DecideRequest'];

/** Body für `POST /playback/decide` (Profil nur über `detectDeviceProfile()`, D84; `exactOptionalPropertyTypes`). */
export function decideBody(itemId: string, uiLanguage: string, input: DecideInput): DecideRequest {
  return {
    itemId,
    deviceProfile: detectDeviceProfile(),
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

/**
 * Der Player auf `/play/$id` (M3 Welle 2, `m3-player-web`): `decide` mit Geräteprofil, UI-Sprache und Position, dann
 * Direct Play oder HLS (`MediaEngine`), Ablauf D35 (`PlaybackMachine`), Spurwechsel (`TrackMenu`). Kein `loop`, nicht
 * stumm, kein `navigator.wakeLock` (PLAYBACK „Progress im Pausenzustand“ Folge 1). Wartet auf `stallSeconds` aus
 * `/system/info` (ohne Antwort 10).
 */
export function Player({ item, loadHls = defaultLoadHls, onEnded }: { readonly item: ItemDetail; readonly loadHls?: HlsLoader; readonly onEnded?: () => void }) {
  const { t } = useTranslation();
  const info = useSystemInfo();
  if (info.isPending) return <p role="status">{t('player.status.starting')}</p>;
  const stallSeconds = Number(info.data?.stallSeconds ?? 10) || 10;
  return <PlayerCore item={item} loadHls={loadHls} stallSeconds={stallSeconds} onEnded={onEnded} />;
}

function PlayerCore({ item, loadHls, stallSeconds, onEnded }: { readonly item: ItemDetail; readonly loadHls: HlsLoader; readonly stallSeconds: number; readonly onEnded: (() => void) | undefined }) {
  const { t, i18n } = useTranslation();
  const { api, session, baseUrl } = useServices();
  const videoRef = useRef<HTMLVideoElement>(null);
  const machineRef = useRef<PlaybackMachine | null>(null);
  const languageRef = useRef(i18n.language);
  const [view, setView] = useState<PlayerView>({ kind: 'starting' });
  const [decision, setDecision] = useState<DecideResponse | undefined>(undefined);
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
      onView: (next) => {
        setView(next);
        if (next.kind === 'playing') setDecision(next.decision);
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
  const retry = useCallback(() => {
    void machineRef.current?.retry();
  }, []);

  return (
    <div className="player">
      <video ref={videoRef} className="player-video" controls playsInline preload="auto" aria-label={t('player.video', { title: item.title })} onEnded={onEnded}>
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
      <PlayerStatus view={view} onRetry={retry} />
      {decision !== undefined && (
        <>
          <p className="player-mode">
            {t('player.mode', { mode: t(`player.modes.${decision.mode}`) })}
            {decision.reasons.length > 0 && ` (${decision.reasons.map((r) => t(`playback.reasons.${r}`, { defaultValue: r })).join(', ')})`}
          </p>
          <TrackMenu decision={decision} onChange={changeTracks} />
        </>
      )}
    </div>
  );
}
