import { Link } from '@tanstack/react-router';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Tag } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import { formatDate } from '../ui/format';
import { IconButton } from '../ui/IconButton';
import { useSetBell, useSetVideoState, type YouTubeSubscriptionView, type YouTubeVideoView } from './api';
import './youtube.css';

/** One video of a list: opens the watch page with the list it came from, and the watched toggle. */
function VideoCard({ libraryId, video, from }: { readonly libraryId: string; readonly video: YouTubeVideoView; readonly from: string }) {
  const { t, i18n } = useTranslation();
  const setState = useSetVideoState(libraryId);
  const position = video.position === null || video.position === undefined ? undefined : Number(video.position);
  return (
    <li className={video.watched ? 'youtube-video is-watched' : 'youtube-video'}>
      <Link
        to="/youtube/$libraryId/watch/$videoId"
        params={{ libraryId, videoId: video.videoId }}
        search={{ from, ...(position === undefined ? {} : { position }) }}
        className="youtube-video-link"
      >
        <img src={video.thumbUrl} alt="" loading="lazy" referrerPolicy="no-referrer" width={320} height={180} />
        <span className="youtube-video-title">{video.title}</span>
      </Link>
      <p className="youtube-video-meta">
        {video.channelTitle} · {formatDate(video.publishedAt, i18n.language)}
      </p>
      <div className="youtube-video-state">
        {video.watched && <Tag tone="ok">{t('youtube.feed.watched')}</Tag>}
        <IconButton
          icon="check"
          tipAlign="end"
          pressed={video.watched}
          label={video.watched ? t('youtube.feed.markUnwatched', { title: video.title }) : t('youtube.feed.markWatched', { title: video.title })}
          disabled={setState.isPending}
          onClick={() => { setState.mutate({ videoId: video.videoId, watched: !video.watched }); }}
        />
      </div>
      <ErrorText error={setState.error} />
    </li>
  );
}

export function VideoList({
  libraryId,
  videos,
  from,
  label,
}: {
  readonly libraryId: string;
  readonly videos: readonly YouTubeVideoView[];
  readonly from: string;
  readonly label: string;
}) {
  return (
    <ul className="youtube-list youtube-videos" aria-label={label}>
      {videos.map((video, index) => (
        <VideoCard key={`${video.videoId}:${String(video.position ?? index)}`} libraryId={libraryId} video={video} from={from} />
      ))}
    </ul>
  );
}

/** The bell of one subscribed channel: on = new videos notify, off = muted in Snugshelf only. */
export function BellToggle({ libraryId, channel }: { readonly libraryId: string; readonly channel: Pick<YouTubeSubscriptionView, 'channelId' | 'title' | 'bell'> }) {
  const { t } = useTranslation();
  const setBell = useSetBell(libraryId);
  return (
    <>
      <IconButton
        icon={channel.bell ? 'bellRing' : 'bellOff'}
        tipAlign="end"
        pressed={channel.bell}
        label={t('youtube.channels.bell', { name: channel.title })}
        disabled={setBell.isPending}
        onClick={() => { setBell.mutate({ channelId: channel.channelId, on: !channel.bell }); }}
      />
      <ErrorText error={setBell.error} />
    </>
  );
}

export function MoreButton({ shown, busy, onMore }: { readonly shown: boolean; readonly busy: boolean; readonly onMore: () => void }): ReactNode {
  const { t } = useTranslation();
  if (!shown) return null;
  return <IconButton icon="chevronDown" label={t('youtube.feed.more')} disabled={busy} onClick={onMore} />;
}
