import { useMemo, type RefObject } from 'react';
import { clampSeek, formatClock, media as control, type MediaState } from './mediaState';

export interface TimeText {
  /** Text shown in the bar. */
  readonly time: string;
  /** `aria-valuetext` of the seek bar or the progress. */
  readonly valueText: string;
}

/** A seekable range: `start`, `end`, `position` and the arguments of `seek`/`format` are seconds on one axis. */
export interface SeekTimeline {
  readonly kind: 'seek';
  readonly start: number;
  readonly end: number;
  readonly position: number;
  readonly seek: (seconds: number) => void;
  readonly format: (seconds: number) => TimeText;
}

/** Non-interactive progress (0..1), e.g. of a running program that cannot be seeked. */
export interface ProgressTimeline {
  readonly kind: 'progress';
  readonly fraction: number;
  readonly format: () => TimeText;
}

export type PlayerTimeline = SeekTimeline | ProgressTimeline;

/** What the shared controls operate on, independent of the element or engine behind it. */
export interface PlayerTransport {
  readonly paused: boolean;
  readonly muted: boolean;
  /** 0..1 */
  readonly volume: number;
  readonly togglePlay: () => void;
  readonly toggleMute: () => void;
  /** 0..1; 0 mutes. */
  readonly setVolume: (volume01: number) => void;
  readonly timeline: PlayerTimeline | null;
  /** Shown in place of the timeline's text when `timeline` is null. */
  readonly timeText: string | null;
  readonly skip: ((deltaSeconds: number) => void) | null;
  readonly rate: { readonly value: number; readonly set: (rate: number) => void } | null;
  readonly pictureInPicture: (() => void) | null;
}

export const seekStep = 10;

const pipSupported = () => typeof document !== 'undefined' && document.pictureInPictureEnabled;

/** Toggles playback; `play()` may fail (autoplay block), then the button stays on "Play". */
export function togglePlay(video: HTMLVideoElement | null) {
  if (video === null) return;
  if (video.paused) void Promise.resolve(video.play()).catch(() => undefined);
  else video.pause();
}

export function formatVideoTime(seconds: number, duration: number): TimeText {
  const text = `${formatClock(seconds)} / ${formatClock(duration)}`;
  return { time: text, valueText: text };
}

/** Transport of one `<video>` with the state from `useMediaState`. */
export function useVideoTransport(videoRef: RefObject<HTMLVideoElement | null>, media: MediaState): PlayerTransport {
  const { paused, muted, volume, currentTime, duration, rate } = media;
  return useMemo<PlayerTransport>(
    () => ({
      paused,
      muted,
      volume,
      togglePlay: () => {
        togglePlay(videoRef.current);
      },
      toggleMute: () => {
        control.toggleMute(videoRef.current);
      },
      setVolume: (volume01: number) => {
        control.setVolume(videoRef.current, volume01);
      },
      timeline: {
        kind: 'seek',
        start: 0,
        end: Math.max(duration, 0),
        position: Math.min(currentTime, duration),
        seek: (seconds: number) => {
          control.setTime(videoRef.current, seconds);
        },
        format: (seconds: number) => formatVideoTime(seconds, duration),
      },
      timeText: null,
      skip: (delta: number) => {
        const video = videoRef.current;
        if (video !== null) control.setTime(video, clampSeek(video.currentTime, delta, duration));
      },
      rate: {
        value: rate,
        set: (next: number) => {
          control.setRate(videoRef.current, next);
        },
      },
      pictureInPicture: pipSupported()
        ? () => {
            control.togglePictureInPicture(videoRef.current);
          }
        : null,
    }),
    [videoRef, paused, muted, volume, currentTime, duration, rate],
  );
}
