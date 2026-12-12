import { useEffect, useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { PageHeader, Tag } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import { formatDate } from '../ui/format';
import { IconButton, IconLink } from '../ui/IconButton';
import { useMarkUnavailable, useSetVideoState, useYouTubeLibrary, useYouTubeVideo, type YouTubeVideoView } from './api';
import {
  embedUrl,
  handshakeMessages,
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
import './youtube.css';

/**
 * The youtube-nocookie frame, driven only through postMessage (no `iframe_api` script): progress, watched at 90 %,
 * the stored position and the error state. Mounted once per video, so the frame never reloads while the state changes.
 */
function Player({ libraryId, video, onFailure }: { readonly libraryId: string; readonly video: YouTubeVideoView; readonly onFailure: (failure: PlayerFailure) => void }) {
  const { t } = useTranslation();
  const frame = useRef<HTMLIFrameElement>(null);
  const [src] = useState(() => embedUrl(video.videoId, window.location.origin, startSeconds(video)));
  const setState = useSetVideoState(libraryId);
  const markUnavailable = useMarkUnavailable(libraryId);
  const save = useRef(setState.mutate);
  const unavailable = useRef(markUnavailable.mutate);
  const failed = useRef(onFailure);
  useEffect(() => {
    save.current = setState.mutate;
    unavailable.current = markUnavailable.mutate;
    failed.current = onFailure;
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
        const failure = playerFailure(message.code);
        if (failure === 'unavailable') unavailable.current(videoId);
        failed.current(failure);
        return;
      }
      const state = message.kind === 'state' ? message.state : message.kind === 'progress' ? message.state : null;
      if (message.kind === 'progress' && message.currentTime !== null) {
        position = message.currentTime;
        if (message.duration !== null && reachedWatched(message.currentTime, message.duration)) markWatched();
        else if (Math.abs(message.currentTime - saved) >= positionStepSeconds) store();
      }
      if (state === playerStates.ended) markWatched();
      else if (state === playerStates.paused && position !== null && position !== saved) store();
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

/** Embedded player of one video `/youtube/$libraryId/watch/$videoId` (D155 (i)). */
export const YouTubeWatchPage: (props: { readonly libraryId: string; readonly videoId: string }) => ReactNode = ({ libraryId, videoId }) => {
  const { t, i18n } = useTranslation();
  const library = useYouTubeLibrary(libraryId);
  const video = useYouTubeVideo(libraryId, videoId);
  const setState = useSetVideoState(libraryId);
  const [failure, setFailure] = useState<PlayerFailure | null>(null);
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
  const shownFailure = failure ?? (view.unavailable ? 'unavailable' : null);
  return (
    <section className="youtube-watch">
      {back}
      {shownFailure === null ? (
        <Player libraryId={libraryId} video={view} onFailure={setFailure} />
      ) : (
        <Failure failure={shownFailure} videoId={view.videoId} />
      )}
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
