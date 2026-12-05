import { Link } from '@tanstack/react-router';
import { useCallback, useEffect, useId, useRef, useState, type ReactNode, type RefObject } from 'react';
import { useTranslation } from 'react-i18next';
import { Icon, iconPaths } from '../ui/icons';
import { focusQueueCard, QueuePanel, type QueueCardTarget, type QueueSource } from './queue';
import { useScrub } from './scrub';
import type { SubtitlePlacement } from './subtitles';
import { seekStep, type PlayerTransport } from './transport';
import { viewModes, type ViewMode } from './viewMode';

export { ownKeyTargets, useStageControls, idleMs } from './stageControls';
export type { PlayerTransport } from './transport';
export type { QueueCardTarget, QueueEntry, QueueSource } from './queue';

export const controlIcons = {
  play: iconPaths.play,
  pause: 'M8 5v14M16 5v14',
  back: iconPaths.previous,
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
  channelUp: 'M6 15l6-6 6 6',
  channelDown: 'M6 9l6 6 6-6',
  info: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18zM12 11v6M12 7.5v.5',
  queue: iconPaths.playlist,
} as const;

export function IconButton({ label, d, onClick, pressed }: { readonly label: string; readonly d: string; readonly onClick: () => void; readonly pressed?: boolean | undefined }) {
  return (
    <button type="button" className="player-icon" aria-label={label} title={label} onClick={onClick} {...(pressed === undefined ? {} : { 'aria-pressed': pressed })}>
      <Icon d={d} />
    </button>
  );
}

const rates = [0.75, 1, 1.25, 1.5, 2] as const;

export interface NextTarget {
  readonly title: string;
  readonly go: () => void;
}

export type PlayerBack = { readonly to: '/item/$id'; readonly params: { readonly id: string } } | { readonly to: '/livetv' };

export interface PlayerHeading {
  readonly title: string;
  readonly subtitle: string | null;
  readonly back: PlayerBack;
  readonly backLabel: string;
  readonly badge?: ReactNode;
}

/** A text button with a panel; `menu: null` shows the button before there is anything to choose. */
export interface ControlMenu {
  readonly menu: ReactNode;
  readonly label?: string;
}

export interface PlayerControlsProps {
  readonly transport: PlayerTransport;
  readonly heading: PlayerHeading;
  readonly mode: ViewMode;
  readonly onMode: (mode: ViewMode) => void;
  /** False hides the fullscreen view button (no element and no video fullscreen). */
  readonly fullscreenAvailable: boolean;
  readonly active: boolean;
  /** After +/-10 s in the bar: "Up next" or channel down/up. */
  readonly leading?: ReactNode;
  /** After the spacer, before quality: e.g. "Back to live", now/next. */
  readonly trailing?: ReactNode;
  /** "Audio & subtitles" (`TrackMenu`, speed from `transport.rate`); null = no button. */
  readonly tracks: ControlMenu | null;
  /** Quality choice; `label` names the level on the button; null = no button. */
  readonly quality: ControlMenu | null;
  readonly queue: QueueSource | null;
  /** The queue card of the page: in page view the queue button focuses it instead of opening the overlay. */
  readonly queueCard: QueueCardTarget;
  readonly queueOpen: boolean;
  readonly onQueueOpen: (open: boolean) => void;
  /** Subtitle overlay (`SubtitleOverlay`), placed above the bottom bar while the controls are shown. */
  readonly subtitles: (placement: SubtitlePlacement) => ReactNode;
}

type Panel = 'tracks' | 'quality';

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

function BackLink({ back, label }: { readonly back: PlayerBack; readonly label: string }) {
  const common = { className: 'player-icon player-back', 'aria-label': label, title: label } as const;
  const icon = <Icon d={controlIcons.back} />;
  return back.to === '/livetv' ? (
    <Link to="/livetv" {...common}>
      {icon}
    </Link>
  ) : (
    <Link to="/item/$id" params={{ id: back.params.id }} {...common}>
      {icon}
    </Link>
  );
}

/** Back link, title with optional subtitle and the badge (`.player-top`). */
export function PlayerTopBar({ heading }: { readonly heading: PlayerHeading }) {
  return (
    <div className="player-top">
      <BackLink back={heading.back} label={heading.backLabel} />
      <div className="player-heading">
        <strong>{heading.title}</strong>
        {heading.subtitle !== null && <span>{heading.subtitle}</span>}
      </div>
      {heading.badge}
    </div>
  );
}

/** View buttons; the fullscreen one only with `fullscreenAvailable`. */
export function ViewModeGroup({ mode, onMode, fullscreenAvailable }: { readonly mode: ViewMode; readonly onMode: (mode: ViewMode) => void; readonly fullscreenAvailable: boolean }) {
  const { t } = useTranslation();
  return (
    <div role="group" aria-label={t('player.controls.view')} className="player-modes">
      {viewModes
        .filter((m) => m !== 'fullscreen' || fullscreenAvailable)
        .map((m) => (
          <IconButton
            key={m}
            label={t(`player.views.${m}`)}
            d={controlIcons[m]}
            onClick={() => {
              onMode(m);
            }}
            pressed={m === mode}
          />
        ))}
    </div>
  );
}

/** Seek bar or progress of the transport and the time text; the text follows the scrub thumb. */
function useTimelineView(transport: PlayerTransport, label: string): { readonly bar: ReactNode; readonly time: string } {
  const timeline = transport.timeline;
  const seek = timeline?.kind === 'seek' ? timeline.seek : null;
  const scrub = useScrub((seconds) => {
    seek?.(seconds);
  });
  if (timeline === null) return { bar: null, time: transport.timeText ?? '' };
  if (timeline.kind === 'progress') {
    const text = timeline.format();
    return {
      bar: <progress className="player-progress" aria-label={label} aria-valuetext={text.valueText} max={1} value={Math.min(1, Math.max(0, timeline.fraction))} />,
      time: text.time,
    };
  }
  const position = scrub.value ?? timeline.position;
  const text = timeline.format(position);
  return {
    bar: (
      <input
        type="range"
        className="player-seek"
        aria-label={label}
        aria-valuetext={text.valueText}
        min={timeline.start}
        max={Math.max(timeline.end, timeline.start)}
        step={1}
        // A fractional value is stepped by the browser behind React's back; the change event after a key
        // then reported the old position as a second seek (E2E 2026-12-05).
        value={timeline.start + Math.floor(position - timeline.start)}
        onPointerDown={scrub.start}
        onChange={(e) => {
          scrub.change(Number(e.target.value));
        }}
      />
    ),
    time: text.time,
  };
}

/**
 * Shared controls over the picture (design "Player") for any `PlayerTransport`: back link and title at the top, play
 * in the centre, at the bottom timeline and bar (play, -10/+10 s, `leading`, volume, time, `trailing`, quality, queue,
 * "Audio & subtitles", picture in picture, view group). Fades out while playing after `idleMs` (`active`).
 */
export function PlayerControls({ transport, heading, mode, onMode, fullscreenAvailable, active, leading, trailing, tracks, quality, queue, queueCard, queueOpen, onQueueOpen, subtitles }: PlayerControlsProps) {
  const { t } = useTranslation();
  const panelId = useId();
  const queueId = `${panelId}-queue`;
  const [panel, setPanel] = useState<Panel | null>(null);
  const bottomRef = useRef<HTMLDivElement>(null);
  const layerRef = useRef<HTMLDivElement>(null);
  const bottomHeight = useElementHeight(bottomRef);
  const inPage = mode === 'page';
  const showQueue = queueOpen && queue !== null && !inPage;
  const shown = active || transport.paused || panel !== null || showQueue;
  const toggle = (which: Panel) => {
    setPanel(panel === which ? null : which);
  };
  const playLabel = transport.paused ? t('player.play') : t('player.controls.pause');
  const timeline = useTimelineView(transport, t('player.controls.position'));
  const closeQueue = useCallback(() => {
    onQueueOpen(false);
  }, [onQueueOpen]);

  useEffect(() => {
    layerRef.current?.style.setProperty('--player-bottom-height', `${String(bottomHeight)}px`);
  }, [bottomHeight]);

  const iconButton = (label: string, d: string, onClick: () => void, pressed?: boolean) => <IconButton key={label} label={label} d={d} onClick={onClick} pressed={pressed} />;
  const rate = transport.rate;

  return (
    <>
      <div className={shown ? 'player-overlay' : 'player-overlay is-idle'}>
        <PlayerTopBar heading={heading} />

        <div className="player-center">
          <button type="button" className="player-big-play" aria-label={playLabel} onClick={transport.togglePlay}>
            <Icon d={transport.paused ? controlIcons.play : controlIcons.pause} size={34} filled />
          </button>
        </div>

        <div className="player-bottom" ref={bottomRef}>
          {timeline.bar}
          <div className="player-bar">
            {iconButton(playLabel, transport.paused ? controlIcons.play : controlIcons.pause, transport.togglePlay)}
            {transport.skip !== null && (
              <>
                {iconButton(t('player.controls.rewind', { seconds: seekStep }), controlIcons.rewind, () => {
                  transport.skip?.(-seekStep);
                })}
                {iconButton(t('player.controls.forward', { seconds: seekStep }), controlIcons.forward, () => {
                  transport.skip?.(seekStep);
                })}
              </>
            )}
            {leading}
            <div className="player-volume">
              {iconButton(transport.muted ? t('player.controls.unmute') : t('player.controls.mute'), transport.muted || transport.volume === 0 ? controlIcons.muted : controlIcons.volume, transport.toggleMute)}
              <input
                type="range"
                aria-label={t('player.controls.volume')}
                min={0}
                max={100}
                value={transport.muted ? 0 : Math.round(transport.volume * 100)}
                onChange={(e) => {
                  transport.setVolume(Number(e.target.value) / 100);
                }}
              />
            </div>
            <span className="player-time">{timeline.time}</span>
            <span className="player-spacer" />
            {trailing}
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
                <Icon d={controlIcons.quality} />
                <span>{t('player.controls.quality', { quality: quality.label ?? '' })}</span>
              </button>
            )}
            {queue !== null && (
              <button
                type="button"
                className="player-text-button"
                {...(inPage ? {} : { 'aria-expanded': showQueue })}
                aria-controls={inPage ? queueCard.id : queueId}
                onClick={() => {
                  if (inPage) focusQueueCard(queueCard);
                  else onQueueOpen(!queueOpen);
                }}
              >
                <Icon d={controlIcons.queue} />
                <span>{queue.buttonLabel}</span>
              </button>
            )}
            {tracks !== null && (
              <button
                type="button"
                className="player-text-button"
                aria-expanded={panel === 'tracks'}
                aria-controls={panelId}
                onClick={() => {
                  toggle('tracks');
                }}
              >
                <Icon d={controlIcons.tracks} />
                <span>{t('player.controls.tracks')}</span>
              </button>
            )}
            {transport.pictureInPicture !== null && iconButton(t('player.controls.pip'), controlIcons.pip, transport.pictureInPicture)}
            <ViewModeGroup mode={mode} onMode={onMode} fullscreenAvailable={fullscreenAvailable} />
          </div>
        </div>
      </div>
      {subtitles({ raised: shown, offset: bottomHeight })}
      <div className="player-layer" ref={layerRef}>
        {panel === 'quality' && quality !== null && (
          <div className="player-panel" id={`${panelId}-quality`}>
            {quality.menu}
          </div>
        )}
        {panel === 'tracks' && tracks !== null && (
          <div className="player-panel" id={panelId}>
            {tracks.menu}
            {rate !== null && (
              <div className="field">
                <label htmlFor={`${panelId}-rate`}>{t('player.controls.speed')}</label>
                <select
                  id={`${panelId}-rate`}
                  value={String(rate.value)}
                  onChange={(e) => {
                    rate.set(Number(e.target.value));
                  }}
                >
                  {rates.map((r) => (
                    <option key={r} value={String(r)}>
                      {t('player.controls.rate', { rate: r.toLocaleString(undefined, { maximumFractionDigits: 2 }) })}
                    </option>
                  ))}
                </select>
              </div>
            )}
          </div>
        )}
        {showQueue && (
          <QueuePanel source={queue} variant="overlay" id={queueId} onClose={closeQueue} />
        )}
      </div>
    </>
  );
}
