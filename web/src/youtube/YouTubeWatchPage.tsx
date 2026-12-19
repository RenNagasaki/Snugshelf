import { useNavigate } from '@tanstack/react-router';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { PageHeader, Tag } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import { formatDate } from '../ui/format';
import { IconButton, IconLink } from '../ui/IconButton';
import { useNextVideo, useSetVideoState, useYouTubeLibrary, useYouTubeVideo, type YouTubeVideoView } from './api';
import {
  autoplayFallbackMs,
  embedUrl,
  handshakeMessages,
  nextCountdownSeconds,
  parsePlayerMessage,
  playerFailure,
  playerOrigin,
  playerStates,
  positionStepSeconds,
  reachedWatched,
  startSeconds,
  storablePosition,
  watchOnYouTubeUrl,
  type PlayerFailure,
} from './model';
import { videoSource, type YouTubeWatchSearch } from './search';
import './youtube.css';

/**
 * The youtube-nocookie frame, driven only through postMessage (no `iframe_api` script): progress, watched at 90 %,
 * the stored position and the error state. Mounted once per video, so the frame never reloads while the state changes.
 */
function Player({
  libraryId,
  video,
  autoplay,
  onFailure,
  onPlaying,
  onEnded,
}: {
  readonly libraryId: string;
  readonly video: YouTubeVideoView;
  readonly autoplay: boolean;
  readonly onFailure: (failure: PlayerFailure) => void;
  readonly onPlaying: () => void;
  readonly onEnded: () => void;
}) {
  const { t } = useTranslation();
  const frame = useRef<HTMLIFrameElement>(null);
  const [src] = useState(() => embedUrl(video.videoId, window.location.origin, startSeconds(video), autoplay));
  const setState = useSetVideoState(libraryId);
  const save = useRef(setState.mutate);
  const failed = useRef(onFailure);
  const playing = useRef(onPlaying);
  const ended = useRef(onEnded);
  useEffect(() => {
    save.current = setState.mutate;
    failed.current = onFailure;
    playing.current = onPlaying;
    ended.current = onEnded;
  });

  useEffect(() => {
    const videoId = video.videoId;
    let position: number | null = null;
    let saved = startSeconds(video);
    let watchedSent = video.watched;
    const store = (extra: { watched?: boolean } = {}) => {
      if (position === null) return;
      saved = position;
      save.current({ videoId, positionSeconds: storablePosition(position), ...extra });
    };
    const markWatched = () => {
      if (watchedSent) return;
      watchedSent = true;
      store({ watched: true });
      if (position === null) save.current({ videoId, watched: true });
    };
    const onMessage = (event: MessageEvent) => {
      if (event.origin !== playerOrigin || event.source !== frame.current?.contentWindow) return;
      const message = parsePlayerMessage(event.data);
      if (message === null) return;
      if (message.kind === 'error') {
        failed.current(playerFailure(message.code));
        return;
      }
      const state = message.kind === 'state' ? message.state : message.kind === 'progress' ? message.state : null;
      if (message.kind === 'progress' && message.currentTime !== null) {
        position = message.currentTime;
        if (message.duration !== null && reachedWatched(message.currentTime, message.duration)) markWatched();
        else if (Math.abs(message.currentTime - saved) >= positionStepSeconds) store();
      }
      if (state === playerStates.playing) playing.current();
      if (state === playerStates.ended) {
        markWatched();
        ended.current();
      } else if (state === playerStates.paused && position !== null && position !== saved) store();
    };
    window.addEventListener('message', onMessage);
    return () => {
      window.removeEventListener('message', onMessage);
      if (position !== null && position !== saved) store();
    };
    // The listener lives as long as the frame of this one video.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [video.videoId]);

  const handshake = () => {
    const target = frame.current?.contentWindow;
    if (target === null || target === undefined) return;
    for (const message of handshakeMessages(video.videoId)) target.postMessage(message, playerOrigin);
  };

  return (
    <div className="youtube-frame">
      <iframe
        ref={frame}
        src={src}
        title={t('youtube.watch.frame', { title: video.title })}
        allow="autoplay; encrypted-media; fullscreen; picture-in-picture 'none'"
        referrerPolicy="strict-origin-when-cross-origin"
        allowFullScreen
        onLoad={handshake}
      />
    </div>
  );
}

function Failure({ failure, videoId }: { readonly failure: PlayerFailure; readonly videoId: string }) {
  const { t } = useTranslation();
  return (
    <div className="youtube-frame youtube-frame-failed" role="alert">
      <p>{t(`youtube.watch.failures.${failure}`)}</p>
      {failure !== 'unavailable' && (
        <a href={watchOnYouTubeUrl(videoId)} target="_blank" rel="noopener noreferrer">
          {t('youtube.watch.openOnYouTube')}
        </a>
      )}
    </div>
  );
}

/** The next video of the list after the end: counts down, then replaces this page with it (autoplay). */
function NextOverlay({ next, onNow, onCancel }: { readonly next: YouTubeVideoView; readonly onNow: () => void; readonly onCancel: () => void }) {
  const { t } = useTranslation();
  const [left, setLeft] = useState(nextCountdownSeconds);
  const now = useRef(onNow);
  useEffect(() => {
    now.current = onNow;
  });
  useEffect(() => {
    const timer = window.setInterval(() => {
      setLeft((seconds) => seconds - 1);
    }, 1000);
    return () => {
      window.clearInterval(timer);
    };
  }, []);
  useEffect(() => {
    if (left <= 0) now.current();
  }, [left]);
  return (
    <section className="card youtube-next" aria-labelledby="youtube-next-title">
      <h3 id="youtube-next-title">{t('youtube.watch.next.title', { title: next.title })}</h3>
      <p role="status">{t('youtube.watch.next.countdown', { count: Math.max(0, left) })}</p>
      <div className="actions">
        <button type="button" className="primary" onClick={onNow}>
          {t('youtube.watch.next.now')}
        </button>
        <button type="button" onClick={onCancel}>
          {t('youtube.watch.next.cancel')}
        </button>
      </div>
    </section>
  );
}

/** Embedded player of one video `/youtube/$libraryId/watch/$videoId` (D155 (i), D164); `from` plays the list on. */
export const YouTubeWatchPage: (props: { readonly libraryId: string; readonly videoId: string; readonly search: YouTubeWatchSearch }) => ReactNode = ({
  libraryId,
  videoId,
  search,
}) => {
  const { t, i18n } = useTranslation();
  const navigate = useNavigate();
  const source = videoSource(search);
  const library = useYouTubeLibrary(libraryId);
  const video = useYouTubeVideo(libraryId, videoId, source);
  const setState = useSetVideoState(libraryId);
  const nextVideo = useNextVideo(libraryId);
  const [failure, setFailure] = useState<PlayerFailure | null>(null);
  // autoplay: started by the countdown; fallback: it did not play in time, the frame shows its normal start state.
  const [start, setStart] = useState<'normal' | 'autoplay' | 'playing' | 'fallback'>(search.autoplay === 1 ? 'autoplay' : 'normal');
  const [next, setNext] = useState<YouTubeVideoView | null>(null);
  useEffect(() => {
    if (start !== 'autoplay') return undefined;
    const timer = window.setTimeout(() => {
      setStart('fallback');
    }, autoplayFallbackMs);
    return () => {
      window.clearTimeout(timer);
    };
  }, [start]);
  const playing = () => {
    setStart((current) => (current === 'autoplay' ? 'playing' : current));
  };
  const ended = () => {
    if (source === undefined || nextVideo.isPending) return;
    nextVideo.mutate({ videoId, source }, { onSuccess: setNext });
  };
  const playNext = (target: YouTubeVideoView) => {
    const position = target.position === null || target.position === undefined ? undefined : Number(target.position);
    void navigate({
      to: '/youtube/$libraryId/watch/$videoId',
      params: { libraryId, videoId: target.videoId },
      search: { ...(search.from === undefined ? {} : { from: search.from }), ...(position === undefined ? {} : { position }), autoplay: 1 },
      replace: true,
    });
  };
  const back = (
    <IconLink
      to="/youtube/$libraryId"
      params={{ libraryId }}
      icon="back"
      tipAlign="start"
      label={t('youtube.watch.back', { name: library.data?.name ?? t('youtube.library.title') })}
    />
  );
  if (video.error !== null) {
    return (
      <section className="youtube-watch">
        {back}
        <PageHeader title={t('youtube.watch.title')} />
        <ErrorText error={video.error} />
      </section>
    );
  }
  if (video.data === undefined) return <section className="youtube-watch" aria-busy="true">{back}</section>;
  const view = video.data;
  return (
    <section className="youtube-watch">
      {back}
      {failure === null ? (
        <Player
          key={start === 'fallback' ? 'fallback' : 'first'}
          libraryId={libraryId}
          video={view}
          autoplay={start === 'autoplay' || start === 'playing'}
          onFailure={setFailure}
          onPlaying={playing}
          onEnded={ended}
        />
      ) : (
        <Failure failure={failure} videoId={view.videoId} />
      )}
      {next !== null && (
        <NextOverlay
          next={next}
          onNow={() => { playNext(next); }}
          onCancel={() => { setNext(null); }}
        />
      )}
      <ErrorText error={nextVideo.error} />
      <PageHeader
        title={view.title}
        eyebrow={view.channelTitle}
        lead={formatDate(view.publishedAt, i18n.language)}
        actions={
          <>
            {view.watched && <Tag tone="ok">{t('youtube.feed.watched')}</Tag>}
            <IconButton
              icon="check"
              tipAlign="end"
              pressed={view.watched}
              label={view.watched ? t('youtube.feed.markUnwatched', { title: view.title }) : t('youtube.feed.markWatched', { title: view.title })}
              disabled={setState.isPending}
              onClick={() => { setState.mutate({ videoId: view.videoId, watched: !view.watched }); }}
            />
          </>
        }
      />
      <ErrorText error={setState.error} />
    </section>
  );
};
