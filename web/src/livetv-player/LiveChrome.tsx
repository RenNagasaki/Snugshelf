import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react';
import { createPortal } from 'react-dom';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';
import { SubtitleOverlay, type SubtitlePlacement } from '../player/subtitles';
import { imageUrl } from '../ui/items';
import type { LiveEngine, LiveEngineState, LiveProgramState, ProgramView } from './engine';
import { stitchOverlayOf, stitchViewOf, type StitchView, type StitchViewSource } from './stitch';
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
  /** The shared controls are shown: now/next stays open with them. */
  readonly controlsShown: boolean;
  /** A new value opens now/next for `nowNextShowMs` (info button, `i`). */
  readonly showToken: number;
  readonly autoMuted: boolean;
  /** Placement of the stitch subtitles, from the shared controls. */
  readonly placement: SubtitlePlacement;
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

/** Visible channels (raw response, key shared with the Live TV area). */
export function useLiveChannels() {
  const { api } = useServices();
  return useQuery({
    queryKey: ['livetv', 'channels'],
    queryFn: async () => unwrap(await api.GET('/api/v1/channels')),
  });
}

/** One channel (raw response, key shared with the Live TV area). */
export function useLiveChannel(channelId: string) {
  const { api } = useServices();
  return useQuery({
    queryKey: ['livetv', 'channel', channelId],
    queryFn: async () => unwrap(await api.GET('/api/v1/channels/{id}', { params: { path: { id: channelId } } })),
  });
}

/** The channels above and below by number; null where there is no other channel. */
export function useNeighbourChannels(channelId: string): { readonly up: ChannelSummary | null; readonly down: ChannelSummary | null } {
  const list = useLiveChannels().data ?? [];
  return { up: neighbourChannel(list, channelId, 'up'), down: neighbourChannel(list, channelId, 'down') };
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

const noView = () => null;
const noSubscription = () => () => undefined;

function useStitchView(source: StitchViewSource | null): StitchView | null {
  const subscribe = useCallback((listener: () => void) => (source === null ? noSubscription() : source.subscribe(listener)), [source]);
  const current = useMemo(() => (source === null ? noView : () => source.current()), [source]);
  return useSyncExternalStore(subscribe, current);
}

/**
 * Live chrome of both live modes, below the shared controls (D141 of plan `unified-player`): now/next, the auto-mute
 * notice and `data-program-id`; for a stitch engine the now/next overlay, the logo and the text subtitles go into its
 * overlay element above the picture. It renders no buttons and handles no keys: play, volume, channel up/down, the
 * info button and "Back to live" belong to the shared controls of the page (`player/PlayerControls.tsx`).
 */
export function LiveChrome({ state, channelId, engine, engineState, controlsShown, showToken, autoMuted, placement }: LiveChromeProps) {
  const { t, i18n } = useTranslation();
  const { baseUrl } = useServices();
  const queryClient = useQueryClient();
  const channels = useLiveChannels();
  const channel = useLiveChannel(channelId);

  const overlay = stitchOverlayOf(engine);
  const view = useStitchView(stitchViewOf(engine));
  const [shownAtMs, setShownAtMs] = useState<number | null>(null);
  const [loadedLogo, setLoadedLogo] = useState<string | null>(null);

  const program = state?.program ?? null;
  const [lastContent, setLastContent] = useState<ProgramView | null>(null);
  if (isContent(program) && program.id !== lastContent?.id) setLastContent(program);

  const summary = channels.data?.find((c) => c.id === channelId);
  const { now, next } = nowNextOf(state, engineState, summary, lastContent);

  const nowKey = now === null ? null : String(now.id);
  const [openFor, setOpenFor] = useState(nowKey);
  const [openToken, setOpenToken] = useState(showToken);
  const [timedOpen, setTimedOpen] = useState(true);
  if (openFor !== nowKey || openToken !== showToken) {
    setOpenFor(nowKey);
    setOpenToken(showToken);
    setTimedOpen(true);
  }
  useEffect(() => {
    const timer = window.setTimeout(() => {
      setTimedOpen(false);
    }, nowNextShowMs);
    return () => {
      window.clearTimeout(timer);
    };
  }, [nowKey, showToken]);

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
    if (overlay === null || engine === null) return;
    const timer = window.setInterval(() => {
      setShownAtMs(engine.shownAt()?.getTime() ?? null);
    }, logoTickMs);
    return () => {
      window.clearInterval(timer);
    };
  }, [engine, overlay]);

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

  const overlayOpen = timedOpen || controlsShown;
  const nowNext = (
    <div className={overlayOpen ? 'livetv-nownext livetv-nownext-overlay is-open' : 'livetv-nownext livetv-nownext-overlay'} aria-hidden={!overlayOpen || undefined}>
      {line(t('livetvPlayer.chrome.now'), now, 'livetv-nownext-now')}
      {line(t('livetvPlayer.chrome.next'), next, 'livetv-nownext-next')}
    </div>
  );
  const logo = channel.data;
  const logoSrc = logo?.logoUrl == null ? null : imageUrl(baseUrl, logo.logoUrl);

  return (
    <div className="livetv-chrome" data-program-id={programId ?? undefined}>
      {autoMuted && (
        <p className="notice livetv-automuted" role="status">
          {t('livetvPlayer.chrome.autoMuted')}
        </p>
      )}
      {overlay === null
        ? nowNext
        : createPortal(
            <>
              {nowNext}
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
              {view !== null && <StitchSubtitles key={view.decision.sessionId} view={view} baseUrl={baseUrl} placement={placement} />}
            </>,
            overlay,
          )}
    </div>
  );
}

function StitchSubtitles({ view, baseUrl, placement }: { readonly view: StitchView; readonly baseUrl: string; readonly placement: SubtitlePlacement }) {
  const video = useMemo(() => ({ current: view.video }), [view.video]);
  return <SubtitleOverlay video={video} decision={view.decision} placement={placement} baseUrl={baseUrl} />;
}
