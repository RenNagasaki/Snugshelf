import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useCallback, useEffect, useMemo, useRef, useState, useSyncExternalStore, type KeyboardEvent } from 'react';
import { createPortal } from 'react-dom';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';
import { ownKeyTargets } from '../player/PlayerControls';
import { SubtitleOverlay, type SubtitlePlacement } from '../player/subtitles';
import { imageUrl } from '../ui/items';
import type { LiveEngine, LiveEngineState, LiveProgramState, ProgramView } from './engine';
import { stitchMutedEvent, stitchOverlayOf, stitchViewOf, type StitchView, type StitchViewSource } from './stitch';
import '../player/player.css';
import './stitch.css';

export type ChannelSummary = components['schemas']['ChannelSummary'];
export type ChannelView = components['schemas']['ChannelView'];
export type LogoMode = components['schemas']['LogoMode'];

export interface LiveChromeProps {
  readonly state: LiveProgramState | null;
  readonly channelId: string;
  readonly engine: LiveEngine | null;
  readonly engineState: LiveEngineState;
}

/** How long the now/next overlay stays open after tune-in, a content change or the info key. */
export const nowNextShowMs = 5000;
/** Interval of the logo check against `engine.shownAt()`. */
export const logoTickMs = 1000;
const logoPeriodMs = 600_000;
const logoWindowMs = 15_000;

export type ChannelDirection = 'up' | 'down';

/** The channel above (next higher number, wrapping to the lowest) or below; null when there is no other channel. */
export function neighbourChannel(channels: readonly ChannelSummary[], id: string, direction: ChannelDirection): ChannelSummary | null {
  const sorted = [...channels].sort((a, b) => Number(a.number) - Number(b.number));
  const index = sorted.findIndex((channel) => channel.id === id);
  if (index < 0 || sorted.length < 2) return null;
  const step = direction === 'up' ? 1 : -1;
  return sorted[(index + step + sorted.length) % sorted.length] ?? null;
}

/**
 * Logo rule shared with the live HLS burn-in (D-9): `always` everywhere; `intermittent` only on content programs, in
 * the first 15 s of every 10 minutes after the program's `startsAt`.
 */
export function logoVisible(mode: LogoMode, program: ProgramView | null, shownAtMs: number | null): boolean {
  if (mode === 'always') return true;
  if (program?.role !== 'content' || shownAtMs === null) return false;
  const elapsed = shownAtMs - Date.parse(program.startsAt);
  return elapsed >= 0 && elapsed % logoPeriodMs < logoWindowMs;
}

const isContent = (program: ProgramView | null | undefined): program is ProgramView => program?.role === 'content';

/**
 * Content programs only. Live, the channel summary folds fillers into their content program; in `timeshift` the
 * summary is ahead of the picture, so the engine's own programs count.
 */
function nowNextOf(
  state: LiveProgramState | null,
  engineState: LiveEngineState,
  summary: ChannelSummary | undefined,
  lastContent: ProgramView | null,
): { readonly now: ProgramView | null; readonly next: ProgramView | null } {
  const program = state?.program ?? null;
  if (engineState === 'timeshift') {
    const next = state?.next ?? null;
    return {
      now: isContent(program) ? program : lastContent,
      next: isContent(next) ? next : null,
    };
  }
  const folded = summary?.now ?? null;
  const next = summary?.next ?? null;
  return {
    now: isContent(program) ? program : isContent(folded) ? folded : null,
    next: isContent(next) ? next : null,
  };
}

const subtitlePlacement: SubtitlePlacement = { raised: false, offset: 0 };
const noView = () => null;
const noSubscription = () => () => undefined;

function useStitchView(source: StitchViewSource | null): StitchView | null {
  const subscribe = useCallback((listener: () => void) => (source === null ? noSubscription() : source.subscribe(listener)), [source]);
  const current = useMemo(() => (source === null ? noView : () => source.current()), [source]);
  return useSyncExternalStore(subscribe, current);
}

/**
 * Live chrome of both live modes (D-8 of plan `m6-stitch`): live badge, now/next, channel up/down, mute; for a stitch
 * engine the now/next overlay, the logo and the text subtitles go into its overlay element above the picture. Never a
 * seek bar or a second pause control (the page owns pause/resume and "Back to live").
 */
export function LiveChrome({ state, channelId, engine, engineState }: LiveChromeProps) {
  const { t, i18n } = useTranslation();
  const { api, baseUrl } = useServices();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const channels = useQuery({
    queryKey: ['livetv', 'channels'],
    queryFn: async () => unwrap(await api.GET('/api/v1/channels')),
  });
  const channel = useQuery({
    queryKey: ['livetv', 'channel', channelId],
    queryFn: async () =>
      unwrap(
        await api.GET('/api/v1/channels/{id}', {
          params: { path: { id: channelId } },
        }),
      ),
  });

  const overlay = stitchOverlayOf(engine);
  const view = useStitchView(stitchViewOf(engine));
  const [muted, setMuted] = useState(false);
  const [autoMuted, setAutoMuted] = useState(false);
  const [hovered, setHovered] = useState(false);
  const [focused, setFocused] = useState(false);
  const [shownAtMs, setShownAtMs] = useState<number | null>(null);
  const [loadedLogo, setLoadedLogo] = useState<string | null>(null);

  const program = state?.program ?? null;
  const [lastContent, setLastContent] = useState<ProgramView | null>(null);
  if (isContent(program) && program.id !== lastContent?.id) setLastContent(program);

  const summary = channels.data?.find((c) => c.id === channelId);
  const { now, next } = nowNextOf(state, engineState, summary, lastContent);

  const nowKey = now === null ? null : String(now.id);
  const [openFor, setOpenFor] = useState(nowKey);
  const [timedOpen, setTimedOpen] = useState(true);
  const [openToken, setOpenToken] = useState(0);
  if (openFor !== nowKey) {
    setOpenFor(nowKey);
    setTimedOpen(true);
  }
  useEffect(() => {
    const timer = window.setTimeout(() => {
      setTimedOpen(false);
    }, nowNextShowMs);
    return () => {
      window.clearTimeout(timer);
    };
  }, [nowKey, openToken]);

  const programId = program === null ? null : String(program.id);
  const previousProgram = useRef(programId);
  useEffect(() => {
    if (previousProgram.current === programId) return;
    const changed = previousProgram.current !== null;
    previousProgram.current = programId;
    if (changed)
      void queryClient.invalidateQueries({
        queryKey: ['livetv', 'channels'],
        exact: true,
      });
  }, [programId, queryClient]);

  useEffect(() => {
    if (overlay === null) return;
    const onMuted = (event: Event) => {
      const value = (event as CustomEvent<{ readonly muted: boolean }>).detail.muted;
      setMuted(value);
      setAutoMuted(value);
    };
    overlay.addEventListener(stitchMutedEvent, onMuted);
    return () => {
      overlay.removeEventListener(stitchMutedEvent, onMuted);
    };
  }, [overlay]);

  useEffect(() => {
    if (overlay === null || engine === null) return;
    const timer = window.setInterval(() => {
      setShownAtMs(engine.shownAt()?.getTime() ?? null);
    }, logoTickMs);
    return () => {
      window.clearInterval(timer);
    };
  }, [engine, overlay]);

  const list = channels.data ?? [];
  const up = neighbourChannel(list, channelId, 'up');
  const down = neighbourChannel(list, channelId, 'down');
  const tune = (target: ChannelSummary | null) => {
    if (target !== null) void navigate({ to: '/livetv/$id', params: { id: target.id } });
  };
  const toggleMute = () => {
    const value = !muted;
    engine?.setMuted(value);
    setMuted(value);
    setAutoMuted(false);
  };
  const showNowNext = () => {
    setTimedOpen(true);
    setOpenToken((n) => n + 1);
  };

  const onKeyDown = (e: KeyboardEvent<HTMLDivElement>) => {
    if (e.altKey || e.ctrlKey || e.metaKey) return;
    if (e.target instanceof HTMLElement && ownKeyTargets.has(e.target.tagName)) return;
    switch (e.key) {
      case 'ArrowUp':
      case 'PageUp':
        tune(up);
        break;
      case 'ArrowDown':
      case 'PageDown':
        tune(down);
        break;
      case 'm':
        toggleMute();
        break;
      case 'i':
        showNowNext();
        break;
      default:
        return;
    }
    e.preventDefault();
  };

  const time = (value: string) =>
    new Date(value).toLocaleTimeString(i18n.language, {
      hour: '2-digit',
      minute: '2-digit',
      hourCycle: 'h23',
    });
  const line = (label: string, shown: ProgramView | null, className: string) => (
    <p className={className}>
      <span className="livetv-nownext-label">{label}</span>{' '}
      <span className="livetv-nownext-title">
        {shown === null || shown.title === '' ? t('livetvPlayer.chrome.noProgram') : shown.title}
      </span>
      {shown !== null && shown.title !== '' && (
        <>
          {' '}
          <span className="livetv-nownext-time">
            {t('livetvPlayer.chrome.time', {
              start: time(shown.startsAt),
              end: time(shown.endsAt),
            })}
          </span>
        </>
      )}
    </p>
  );
  const nowNext = (className: string, hidden: boolean) => (
    <div className={className} aria-hidden={hidden || undefined}>
      {line(t('livetvPlayer.chrome.now'), now, 'livetv-nownext-now')}
      {line(t('livetvPlayer.chrome.next'), next, 'livetv-nownext-next')}
    </div>
  );

  const overlayOpen = timedOpen || hovered || focused;
  const logo = channel.data;
  const logoSrc = logo?.logoUrl == null ? null : imageUrl(baseUrl, logo.logoUrl);
  const live = engineState === 'playing' || engineState === 'buffering';

  return (
    <div
      className="livetv-chrome"
      data-program-id={programId ?? undefined}
      role="group"
      aria-label={t('livetvPlayer.chrome.label')}
      tabIndex={-1}
      onKeyDown={onKeyDown}
      onMouseEnter={() => {
        setHovered(true);
      }}
      onMouseLeave={() => {
        setHovered(false);
      }}
      onFocus={() => {
        setFocused(true);
      }}
      onBlur={(e) => {
        if (!(e.relatedTarget instanceof Node && e.currentTarget.contains(e.relatedTarget))) setFocused(false);
      }}
    >
      <div className="livetv-chrome-bar">
        {live && <span className="livetv-badge">{t('livetvPlayer.chrome.live')}</span>}
        {down !== null && (
          <button
            type="button"
            onClick={() => {
              tune(down);
            }}
          >
            {t('livetvPlayer.chrome.channelDown')}
          </button>
        )}
        {up !== null && (
          <button
            type="button"
            onClick={() => {
              tune(up);
            }}
          >
            {t('livetvPlayer.chrome.channelUp')}
          </button>
        )}
        <button type="button" onClick={toggleMute}>
          {muted ? t('livetvPlayer.chrome.unmute') : t('livetvPlayer.chrome.mute')}
        </button>
        <button type="button" onClick={showNowNext}>
          {t('livetvPlayer.chrome.info')}
        </button>
      </div>
      {autoMuted && (
        <p className="notice livetv-automuted" role="status">
          {t('livetvPlayer.chrome.autoMuted')}
        </p>
      )}
      {overlay === null
        ? nowNext('livetv-nownext', false)
        : createPortal(
            <>
              {nowNext(
                overlayOpen ? 'livetv-nownext livetv-nownext-overlay is-open' : 'livetv-nownext livetv-nownext-overlay',
                !overlayOpen,
              )}
              {logo !== undefined && logoSrc !== null && loadedLogo !== null && (
                <img
                  className={`livetv-logo livetv-logo-${logo.logoPosition}`}
                  src={loadedLogo}
                  alt=""
                  hidden={!logoVisible(logo.logoMode, program, shownAtMs)}
                />
              )}
              {logoSrc !== null && logoSrc !== loadedLogo && (
                <img
                  className="livetv-logo-loader"
                  src={logoSrc}
                  alt=""
                  hidden
                  onLoad={() => {
                    setLoadedLogo(logoSrc);
                  }}
                />
              )}
              {view !== null && <StitchSubtitles key={view.decision.sessionId} view={view} baseUrl={baseUrl} />}
            </>,
            overlay,
          )}
    </div>
  );
}

function StitchSubtitles({ view, baseUrl }: { readonly view: StitchView; readonly baseUrl: string }) {
  const video = useMemo(() => ({ current: view.video }), [view.video]);
  return <SubtitleOverlay video={video} decision={view.decision} placement={subtitlePlacement} baseUrl={baseUrl} />;
}
