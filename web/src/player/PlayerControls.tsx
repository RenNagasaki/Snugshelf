import { Link } from '@tanstack/react-router';
import { useEffect, useId, useRef, useState, type ReactNode, type RefObject } from 'react';
import { useTranslation } from 'react-i18next';
import { clampSeek, formatClock, media as control, type MediaState } from './mediaState';
import { useScrub } from './scrub';
import type { SubtitlePlacement } from './subtitles';
import { viewModes, type ViewMode } from './viewMode';

const icons = {
  play: 'M7 4v16l13-8z',
  pause: 'M8 5v14M16 5v14',
  back: 'M15 5l-7 7 7 7',
  rewind: 'M4 12a8 8 0 1 0 3-6.2M4 4v5h5',
  forward: 'M20 12a8 8 0 1 1-3-6.2M20 4v5h-5',
  next: 'M5 5l10 7-10 7zM19 5v14',
  volume: 'M4 9v6h4l5 4V5L8 9zM16 9a4 4 0 0 1 0 6',
  muted: 'M4 9v6h4l5 4V5L8 9zM17 9l4 6M21 9l-4 6',
  tracks: 'M3 6h18v12H3zM7 12h4M13 12h4M7 15h7',
  quality: 'M3 6h18v12H3zM7 10v4M7 12h3M10 10v4M13 10v4h2a2 2 0 0 0 0-4z',
  pip: 'M3 5h18v14H3zM12 12h7v5h-7z',
  page: 'M3 5h18v14H3zM7 9h10v6H7z',
  window: 'M3 4h18v16H3zM3 8h18',
  fullscreen: 'M4 9V4h5M20 9V4h-5M4 15v5h5M20 15v5h-5',
} as const;

function Icon({ d, size = 22, filled = false }: { readonly d: string; readonly size?: number; readonly filled?: boolean }) {
  return (
    <svg aria-hidden="true" width={size} height={size} viewBox="0 0 24 24" fill={filled ? 'currentColor' : 'none'} stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">
      <path d={d} />
    </svg>
  );
}

function IconButton({ label, d, onClick, pressed }: { readonly label: string; readonly d: string; readonly onClick: () => void; readonly pressed: boolean | undefined }) {
  return (
    <button type="button" className="player-icon" aria-label={label} title={label} onClick={onClick} {...(pressed === undefined ? {} : { 'aria-pressed': pressed })}>
      <Icon d={d} />
    </button>
  );
}

const rates = [0.75, 1, 1.25, 1.5, 2] as const;
export const seekStep = 10;
export const idleMs = 3000;

export interface NextTarget {
  readonly title: string;
  readonly go: () => void;
}

export interface PlayerHeading {
  readonly title: string;
  readonly subtitle: string | null;
  readonly backTo: string;
}

interface ControlsProps {
  readonly video: RefObject<HTMLVideoElement | null>;
  readonly media: MediaState;
  readonly heading: PlayerHeading;
  readonly mode: ViewMode;
  readonly onMode: (mode: ViewMode) => void;
  readonly next: NextTarget | null;
  readonly active: boolean;
  /** Spurwahl (`TrackMenu`) für das Feld „Audio & Untertitel“. */
  readonly tracks: ReactNode;
  /** Qualitätswahl (`QualityMenu`) und die gewählte Stufe als Text auf dem Knopf, `null` vor dem ersten `decide`. */
  readonly quality: { readonly menu: ReactNode; readonly label: string } | null;
  /** Subtitle overlay (`SubtitleOverlay`), placed above the bottom bar while the controls are shown. */
  readonly subtitles: (placement: SubtitlePlacement) => ReactNode;
}

type Panel = 'tracks' | 'quality';

/** Wiedergabe umschalten; `play()` darf scheitern (Autoplay-Sperre), dann bleibt der Knopf auf „Abspielen“. */
export function togglePlay(video: HTMLVideoElement | null) {
  if (video === null) return;
  if (video.paused) void Promise.resolve(video.play()).catch(() => undefined);
  else video.pause();
}

export function seekBy(video: HTMLVideoElement | null, delta: number, duration: number) {
  if (video !== null) video.currentTime = clampSeek(video.currentTime, delta, duration);
}

/** Height of an element in px, updated on resize (0 without `ResizeObserver`). */
function useElementHeight(ref: RefObject<HTMLElement | null>): number {
  const [height, setHeight] = useState(0);
  useEffect(() => {
    const element = ref.current;
    if (element === null || typeof ResizeObserver === 'undefined') return;
    const observer = new ResizeObserver(() => {
      setHeight(element.offsetHeight);
    });
    observer.observe(element);
    return () => {
      observer.disconnect();
    };
  }, [ref]);
  return height;
}

const pipSupported = () => typeof document !== 'undefined' && document.pictureInPictureEnabled;

/**
 * Eigene Bedienung über dem Video (Designvorlage „Player“): oben Rückweg und Titel, in der Mitte Abspielen, unten
 * Zeitleiste, Sprünge, nächster Titel, Lautstärke, Zeit, Qualität, „Audio & Untertitel“ (Spuren und Tempo), Bild-in-Bild und
 * die drei Ansichten. Blendet sich beim Abspielen nach 3 s ohne Bewegung aus (`active`).
 */
export function PlayerControls({ video, media, heading, mode, onMode, next, active, tracks, quality, subtitles }: ControlsProps) {
  const { t } = useTranslation();
  const panelId = useId();
  const [panel, setPanel] = useState<Panel | null>(null);
  const bottomRef = useRef<HTMLDivElement>(null);
  const bottomHeight = useElementHeight(bottomRef);
  const shown = active || media.paused || panel !== null;
  const toggle = (which: Panel) => {
    setPanel(panel === which ? null : which);
  };
  const playLabel = media.paused ? t('player.play') : t('player.controls.pause');
  const scrub = useScrub((seconds) => {
    control.setTime(video.current, seconds);
  });
  const position = scrub.value ?? Math.min(media.currentTime, media.duration);

  const iconButton = (label: string, d: string, onClick: () => void, pressed?: boolean) => (
    <IconButton key={label} label={label} d={d} onClick={onClick} pressed={pressed} />
  );

  return (
    <>
      <div className={shown ? 'player-overlay' : 'player-overlay is-idle'}>
        <div className="player-top">
          <Link to="/item/$id" params={{ id: heading.backTo }} className="player-icon player-back" aria-label={t('player.back')} title={t('player.back')}>
            <Icon d={icons.back} />
          </Link>
          <div className="player-heading">
            <strong>{heading.title}</strong>
            {heading.subtitle !== null && <span>{heading.subtitle}</span>}
          </div>
        </div>

        <div className="player-center">
          <button
            type="button"
            className="player-big-play"
            aria-label={playLabel}
            onClick={() => {
              togglePlay(video.current);
            }}
          >
            <Icon d={media.paused ? icons.play : icons.pause} size={34} filled />
          </button>
        </div>

        <div className="player-bottom" ref={bottomRef}>
          {panel === 'quality' && quality !== null && (
            <div className="player-panel" id={`${panelId}-quality`}>
              {quality.menu}
            </div>
          )}
          {panel === 'tracks' && (
            <div className="player-panel" id={panelId}>
              {tracks}
              <div className="field">
                <label htmlFor={`${panelId}-rate`}>{t('player.controls.speed')}</label>
                <select
                  id={`${panelId}-rate`}
                  value={String(media.rate)}
                  onChange={(e) => {
                    control.setRate(video.current, Number(e.target.value));
                  }}
                >
                  {rates.map((r) => (
                    <option key={r} value={String(r)}>
                      {t('player.controls.rate', { rate: r.toLocaleString(undefined, { maximumFractionDigits: 2 }) })}
                    </option>
                  ))}
                </select>
              </div>
            </div>
          )}
          <input
            type="range"
            className="player-seek"
            aria-label={t('player.controls.position')}
            aria-valuetext={`${formatClock(position)} / ${formatClock(media.duration)}`}
            min={0}
            max={Math.max(media.duration, 0)}
            step={1}
            value={position}
            onPointerDown={scrub.start}
            onChange={(e) => {
              scrub.change(Number(e.target.value));
            }}
          />
          <div className="player-bar">
            {iconButton(playLabel, media.paused ? icons.play : icons.pause, () => {
              togglePlay(video.current);
            })}
            {iconButton(t('player.controls.rewind', { seconds: seekStep }), icons.rewind, () => {
              seekBy(video.current, -seekStep, media.duration);
            })}
            {iconButton(t('player.controls.forward', { seconds: seekStep }), icons.forward, () => {
              seekBy(video.current, seekStep, media.duration);
            })}
            {next !== null && iconButton(t('player.controls.next', { title: next.title }), icons.next, next.go)}
            <div className="player-volume">
              {iconButton(media.muted ? t('player.controls.unmute') : t('player.controls.mute'), media.muted || media.volume === 0 ? icons.muted : icons.volume, () => {
                control.toggleMute(video.current);
              })}
              <input
                type="range"
                aria-label={t('player.controls.volume')}
                min={0}
                max={100}
                value={media.muted ? 0 : Math.round(media.volume * 100)}
                onChange={(e) => {
                  control.setVolume(video.current, Number(e.target.value));
                }}
              />
            </div>
            <span className="player-time">
              {formatClock(position)} / {formatClock(media.duration)}
            </span>
            <span className="player-spacer" />
            {quality !== null && (
              <button
                type="button"
                className="player-text-button"
                aria-expanded={panel === 'quality'}
                aria-controls={`${panelId}-quality`}
                onClick={() => {
                  toggle('quality');
                }}
              >
                <Icon d={icons.quality} />
                <span>{t('player.controls.quality', { quality: quality.label })}</span>
              </button>
            )}
            <button
              type="button"
              className="player-text-button"
              aria-expanded={panel === 'tracks'}
              aria-controls={panelId}
              onClick={() => {
                toggle('tracks');
              }}
            >
              <Icon d={icons.tracks} />
              <span>{t('player.controls.tracks')}</span>
            </button>
            {pipSupported() &&
              iconButton(t('player.controls.pip'), icons.pip, () => {
                control.togglePictureInPicture(video.current);
              })}
            <div role="group" aria-label={t('player.controls.view')} className="player-modes">
              {viewModes.map((m) =>
                iconButton(
                  t(`player.views.${m}`),
                  icons[m],
                  () => {
                    onMode(m);
                  },
                  m === mode,
                ),
              )}
            </div>
          </div>
        </div>
      </div>
      {subtitles({ raised: shown, offset: bottomHeight })}
    </>
  );
}

