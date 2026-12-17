import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { PageHeader } from '../ui/blocks';
import { ErrorText, Notice } from '../ui/forms';
import { IconLink } from '../ui/IconButton';
import { useChannelUploads, useYouTubeLibrary, useYouTubePlaylist } from './api';
import { BellToggle, MoreButton, VideoList } from './parts';
import './youtube.css';

function BackToLibrary({ libraryId }: { readonly libraryId: string }) {
  const { t } = useTranslation();
  const library = useYouTubeLibrary(libraryId);
  return (
    <IconLink
      to="/youtube/$libraryId"
      params={{ libraryId }}
      icon="back"
      tipAlign="start"
      label={t('youtube.watch.back', { name: library.data?.name ?? t('youtube.library.title') })}
    />
  );
}

/** Uploads of one subscribed channel `/youtube/$libraryId/channel/$channelId`, newest first, with its bell. */
export const YouTubeChannelPage: (props: { readonly libraryId: string; readonly channelId: string }) => ReactNode = ({ libraryId, channelId }) => {
  const { t } = useTranslation();
  const uploads = useChannelUploads(libraryId, channelId);
  const first = uploads.data?.pages[0];
  const videos = uploads.data?.pages.flatMap((p) => p.items) ?? [];
  return (
    <section className="youtube-page">
      <BackToLibrary libraryId={libraryId} />
      <PageHeader
        title={first?.title ?? t('youtube.channel.title')}
        actions={first === undefined ? undefined : <BellToggle libraryId={libraryId} channel={{ channelId, title: first.title, bell: first.bell }} />}
      />
      <ErrorText error={uploads.error} />
      {uploads.isSuccess && videos.length === 0 && <p>{t('youtube.channel.empty')}</p>}
      {videos.length > 0 && <VideoList libraryId={libraryId} videos={videos} from={`channel:${channelId}`} label={t('youtube.channel.uploads')} />}
      <MoreButton shown={uploads.hasNextPage} busy={uploads.isFetchingNextPage} onMore={() => { void uploads.fetchNextPage(); }} />
    </section>
  );
};

/** Entries of one own playlist `/youtube/$libraryId/playlist/$playlistId` in playlist order. */
export const YouTubePlaylistPage: (props: { readonly libraryId: string; readonly playlistId: string }) => ReactNode = ({ libraryId, playlistId }) => {
  const { t } = useTranslation();
  const playlist = useYouTubePlaylist(libraryId, playlistId);
  return (
    <section className="youtube-page">
      <BackToLibrary libraryId={libraryId} />
      <PageHeader title={playlist.data?.title ?? t('youtube.playlist.title')} />
      <ErrorText error={playlist.error} />
      {playlist.data?.items.length === 0 && <p>{t('youtube.playlist.empty')}</p>}
      {playlist.data !== undefined && playlist.data.items.length > 0 && (
        <VideoList libraryId={libraryId} videos={playlist.data.items} from={`playlist:${playlistId}`} label={playlist.data.title} />
      )}
      {playlist.data?.truncated === true && <Notice>{t('youtube.playlist.truncated')}</Notice>}
    </section>
  );
};
