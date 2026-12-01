import { useEffect, useState, type RefObject } from 'react';

export interface MediaState {
  readonly paused: boolean;
  readonly currentTime: number;
  readonly duration: number;
  readonly volume: number;
  readonly muted: boolean;
  readonly rate: number;
}

const initial: MediaState = { paused: true, currentTime: 0, duration: 0, volume: 1, muted: false, rate: 1 };

const events = ['play', 'pause', 'playing', 'timeupdate', 'durationchange', 'loadedmetadata', 'volumechange', 'ratechange', 'seeking', 'seeked', 'emptied'] as const;

function read(video: HTMLVideoElement): MediaState {
  return {
    paused: video.paused,
    currentTime: Number.isFinite(video.currentTime) ? video.currentTime : 0,
    duration: Number.isFinite(video.duration) ? video.duration : 0,
    volume: video.volume,
    muted: video.muted,
    rate: video.playbackRate,
  };
}

/** Zustand des `<video>` für die eigene Bedienung (statt `controls`), aus den Medien-Ereignissen. */
export function useMediaState(ref: RefObject<HTMLVideoElement | null>, fallbackDuration: number): MediaState {
  const [state, setState] = useState(initial);
  useEffect(() => {
    const video = ref.current;
    if (video === null) return;
    const update = () => {
      setState(read(video));
    };
    for (const e of events) video.addEventListener(e, update);
    update();
    return () => {
      for (const e of events) video.removeEventListener(e, update);
    };
  }, [ref]);
  return state.duration > 0 ? state : { ...state, duration: fallbackDuration };
}

/** Sekunden als `m:ss` bzw. `h:mm:ss`. */
export function formatClock(seconds: number): string {
  const total = Math.max(0, Math.floor(seconds));
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = String(total % 60).padStart(2, '0');
  return h > 0 ? `${String(h)}:${String(m).padStart(2, '0')}:${s}` : `${String(m)}:${s}`;
}

/** Ziel eines Sprungs, auf `[0, duration]` begrenzt (ohne bekannte Dauer nur nach unten). */
export function clampSeek(current: number, delta: number, duration: number): number {
  const target = Math.max(0, current + delta);
  return duration > 0 ? Math.min(duration, target) : target;
}

/** Änderungen am `<video>` außerhalb von Komponenten (React-Regel: Props und Refs nicht in der Komponente ändern). */
export const media = {
  setTime(video: HTMLVideoElement | null, seconds: number) {
    if (video !== null) video.currentTime = seconds;
  },
  toggleMute(video: HTMLVideoElement | null) {
    if (video !== null) video.muted = !video.muted;
  },
  setVolume(video: HTMLVideoElement | null, percent: number) {
    if (video === null) return;
    video.volume = percent / 100;
    video.muted = percent === 0;
  },
  setRate(video: HTMLVideoElement | null, rate: number) {
    if (video !== null) video.playbackRate = rate;
  },
  togglePictureInPicture(video: HTMLVideoElement | null) {
    if (video === null) return;
    const action = document.pictureInPictureElement === video ? document.exitPictureInPicture() : video.requestPictureInPicture();
    void Promise.resolve(action).catch(() => undefined);
  },
};
