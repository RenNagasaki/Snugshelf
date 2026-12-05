import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import type { TFunction } from 'i18next';
import { formatTime } from '../livetv/time';
import { formatClock, media } from '../player/mediaState';
import type { PlayerTimeline, PlayerTransport, TimeText } from '../player/transport';
import type { LiveEngine, LiveEngineState, LiveProgramState } from './engine';
import { correctionThresholdMs as liveHlsThresholdMs } from './liveHls';
import { correctionThresholdMs as stitchThresholdMs, stitchMutedEvent, stitchOverlayOf } from './stitch';

/** Interval of the transport's own refresh of the shown time and the seek range. */
export const transportTickMs = 1000;

export interface LiveTransport extends PlayerTransport {
  /** The engine muted itself because the browser refused to play with sound. */
  readonly autoMuted: boolean;
}

/** "LIVE · HH:MM" of the shown time while behind live by less than `thresholdMs`, else "-m:ss" behind live. */
export function liveTimeText(t: TFunction, language: string, behindLiveMs: number, shownAtMs: number, thresholdMs: number): TimeText {
  if (behindLiveMs < thresholdMs) {
    const time = formatTime(shownAtMs, language);
    return { time: t('livetvPlayer.time.live', { time }), valueText: t('livetvPlayer.time.liveValue', { time }) };
  }
  const time = formatClock(behindLiveMs / 1000);
  return { time: t('livetvPlayer.time.behind', { time }), valueText: t('livetvPlayer.time.behindValue', { time }) };
}

interface Snapshot {
  readonly engine: LiveEngine | null;
  readonly engineState: LiveEngineState;
  readonly behindLiveMs: number;
  readonly tick: number;
  readonly shownAt: number | null;
  readonly range: { readonly start: number; readonly end: number } | null;
  readonly pip: HTMLVideoElement | null;
}

function snapshot(engine: LiveEngine | null, engineState: LiveEngineState, behindLiveMs: number, tick: number): Snapshot {
  const range = engine?.canSeek === true ? engine.seekRange() : null;
  return {
    engine,
    engineState,
    behindLiveMs,
    tick,
    shownAt: engine?.shownAt()?.getTime() ?? null,
    range: range === null ? null : { start: range.start.getTime(), end: range.end.getTime() },
    pip: engine?.pictureInPictureElement() ?? null,
  };
}

interface Audio {
  readonly volume: number;
  readonly muted: boolean;
  readonly autoMuted: boolean;
  /** Last volume above 0, restored when unmuting from volume 0. */
  readonly audible: number;
}

const clamp = (value: number, min: number, max: number) => Math.min(max, Math.max(min, value));

/**
 * Transport of a live engine for the shared controls: pause and resume, volume and mute (with the stitch auto-mute),
 * a seek bar over `seekRange()` where the engine can seek, else the progress of the running program.
 */
export function useLiveTransport(
  engine: LiveEngine | null,
  engineState: LiveEngineState,
  behindLiveMs: number,
  program: LiveProgramState | null,
  onPause: () => void,
): LiveTransport {
  const { t, i18n } = useTranslation();
  const [tick, setTick] = useState(0);
  const [snap, setSnap] = useState(() => snapshot(engine, engineState, behindLiveMs, tick));
  const current =
    snap.engine === engine && snap.engineState === engineState && snap.behindLiveMs === behindLiveMs && snap.tick === tick
      ? snap
      : snapshot(engine, engineState, behindLiveMs, tick);
  if (current !== snap) setSnap(current);

  useEffect(() => {
    if (engine === null) return;
    const timer = window.setInterval(() => {
      setTick((n) => n + 1);
    }, transportTickMs);
    return () => {
      window.clearInterval(timer);
    };
  }, [engine]);

  const [audio, setAudio] = useState<Audio>({ volume: 1, muted: false, autoMuted: false, audible: 1 });
  const audioRef = useRef(audio);
  useEffect(() => {
    audioRef.current = audio;
  }, [audio]);

  // A new engine (channel change, replay) starts at full volume; the viewer's choice carries over.
  useEffect(() => {
    if (engine === null) return;
    const chosen = audioRef.current;
    if (chosen.volume !== 1) engine.setVolume(chosen.volume);
    if (chosen.muted && !chosen.autoMuted) engine.setMuted(true);
  }, [engine]);

  const overlay = stitchOverlayOf(engine);
  useEffect(() => {
    if (overlay === null) return;
    const onMuted = (event: Event) => {
      const value = (event as CustomEvent<{ readonly muted: boolean }>).detail.muted;
      setAudio((a) => ({ ...a, muted: value, autoMuted: value }));
    };
    overlay.addEventListener(stitchMutedEvent, onMuted);
    return () => {
      overlay.removeEventListener(stitchMutedEvent, onMuted);
    };
  }, [overlay]);

  const thresholdMs = engine?.canSeek === true ? liveHlsThresholdMs : stitchThresholdMs;
  const language = i18n.language;
  const shownAt = current.shownAt;
  const text = (behind: number, at: number) => liveTimeText(t, language, behind, at, thresholdMs);

  let timeline: PlayerTimeline | null = null;
  const range = current.range;
  if (engine !== null && engine.canSeek && range !== null && shownAt !== null) {
    const end = Math.max(0, (range.end - range.start) / 1000);
    const position = clamp((shownAt - range.start) / 1000, 0, end);
    timeline = {
      kind: 'seek',
      start: 0,
      end,
      position,
      seek: (seconds) => {
        void engine.seekTo(new Date(range.start + seconds * 1000));
      },
      format: (seconds) => (seconds === position ? text(behindLiveMs, shownAt) : text(Math.max(0, (end - seconds) * 1000), range.start + seconds * 1000)),
    };
  } else if (engine !== null && !engine.canSeek && program !== null && program.program.itemId !== null && shownAt !== null) {
    const startsAt = Date.parse(program.program.startsAt);
    const length = Date.parse(program.program.endsAt) - startsAt;
    timeline = {
      kind: 'progress',
      fraction: length > 0 ? clamp((shownAt - startsAt) / length, 0, 1) : 0,
      format: () => text(behindLiveMs, shownAt),
    };
  }

  const pip = current.pip;
  const canSeek = engine?.canSeek === true;
  return {
    paused: engineState === 'paused',
    muted: audio.muted,
    volume: audio.volume,
    autoMuted: audio.autoMuted,
    togglePlay: () => {
      if (engine === null) return;
      if (engineState === 'paused') void engine.resume();
      else onPause();
    },
    toggleMute: () => {
      if (engine === null) return;
      if (audio.muted && audio.volume === 0) {
        engine.setVolume(audio.audible);
        setAudio({ volume: audio.audible, muted: false, autoMuted: false, audible: audio.audible });
        return;
      }
      engine.setMuted(!audio.muted);
      setAudio({ ...audio, muted: !audio.muted, autoMuted: false });
    },
    setVolume: (volume01) => {
      if (engine === null) return;
      const volume = clamp(volume01, 0, 1);
      engine.setVolume(volume);
      setAudio({ volume, muted: volume === 0, autoMuted: false, audible: volume > 0 ? volume : audio.audible });
    },
    timeline,
    timeText: timeline === null && shownAt !== null ? text(behindLiveMs, shownAt).time : null,
    skip:
      engine !== null && canSeek
        ? (delta) => {
            const at = engine.shownAt();
            if (at !== null) void engine.seekTo(new Date(at.getTime() + delta * 1000));
          }
        : null,
    rate: null,
    pictureInPicture:
      pip !== null && typeof document !== 'undefined' && document.pictureInPictureEnabled
        ? () => {
            media.togglePictureInPicture(pip);
          }
        : null,
  };
}
