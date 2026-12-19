import { Link } from '@tanstack/react-router';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { PageHeader } from '../ui/blocks';
import { ErrorText, Notice } from '../ui/forms';
import { useYouTubeFeed, useYouTubeLibrary, useYouTubePlaylists, useYouTubeSubscriptions, type YouTubeLibraryView } from './api';
import { BellToggle, MoreButton, VideoList } from './parts';
import './youtube.css';

/** Without an active link: the way to `/account/youtube`, or the admin hint without an OAuth client. */
function LinkPrompt({ library }: { readonly library: YouTubeLibraryView }) {
  const { t } = useTranslation();
  if (!library.linkAvailable) {
    return (
      <section className="card youtube-link-prompt" aria-labelledby="youtube-link-title">
        <h3 id="youtube-link-title">{t('youtube.link.notAvailableTitle')}</h3>
        <p>{t('youtube.link.notAvailableText')}</p>
      </section>
    );
  }
  const relink = library.state === 'needs-relink';
  return (
    <section className="card youtube-link-prompt" aria-labelledby="youtube-link-title">
      <h3 id="youtube-link-title">{relink ? t('youtube.link.relinkTitle') : t('youtube.link.title')}</h3>
      <p>{relink ? t('youtube.link.relinkText') : t('youtube.link.text')}</p>
      <Link to="/account/youtube" className="button primary">
        {relink ? t('youtube.account.relink') : t('youtube.account.link')}
      </Link>
    </section>
  );
}

function Subscriptions({ libraryId }: { readonly libraryId: string }) {
  const { t } = useTranslation();
  const subscriptions = useYouTubeSubscriptions(libraryId);
  return (
    <section className="youtube-subscriptions" aria-labelledby="youtube-subscriptions-title">
      <h3 id="youtube-subscriptions-title">{t('youtube.channels.title')}</h3>
      <ErrorText error={subscriptions.error} />
      {subscriptions.data?.items.length === 0 && <p>{t('youtube.channels.none')}</p>}
      {subscriptions.data !== undefined && subscriptions.data.items.length > 0 && (
        <ul className="youtube-row youtube-channels" aria-label={t('youtube.channels.title')}>
          {subscriptions.data.items.map((channel) => (
            <li key={channel.channelId} className="youtube-channel">
              <Link to="/youtube/$libraryId/channel/$channelId" params={{ libraryId, channelId: channel.channelId }} className="youtube-channel-link">
                {channel.thumbUrl !== null && <img src={channel.thumbUrl} alt="" loading="lazy" referrerPolicy="no-referrer" width={88} height={88} />}
                <span className="youtube-channel-name">{channel.title}</span>
              </Link>
              <BellToggle libraryId={libraryId} channel={channel} />
            </li>
          ))}
        </ul>
      )}
      {subscriptions.data?.truncated === true && <Notice>{t('youtube.channels.truncated')}</Notice>}
    </section>
  );
}

function Feed({ libraryId }: { readonly libraryId: string }) {
  const { t } = useTranslation();
  const feed = useYouTubeFeed(libraryId);
  const videos = feed.data?.pages.flatMap((p) => p.items) ?? [];
  const partial = feed.data?.pages.some((p) => p.partial) === true;
  return (
    <section className="youtube-feed" aria-labelledby="youtube-feed-title">
      <h3 id="youtube-feed-title">{t('youtube.feed.title')}</h3>
      <ErrorText error={feed.error} />
      {partial && <Notice>{t('youtube.feed.partial')}</Notice>}
      {feed.isSuccess && videos.length === 0 && <p>{t('youtube.feed.empty')}</p>}
      {videos.length > 0 && <VideoList libraryId={libraryId} videos={videos} from="feed" label={t('youtube.feed.title')} />}
      <MoreButton shown={feed.hasNextPage} busy={feed.isFetchingNextPage} onMore={() => { void feed.fetchNextPage(); }} />
    </section>
  );
}

function Playlists({ libraryId }: { readonly libraryId: string }) {
  const { t } = useTranslation();
  const playlists = useYouTubePlaylists(libraryId);
  return (
    <section className="youtube-playlists" aria-labelledby="youtube-playlists-title">
      <h3 id="youtube-playlists-title">{t('youtube.playlists.title')}</h3>
      <ErrorText error={playlists.error} />
      {playlists.data?.items.length === 0 && <p>{t('youtube.playlists.none')}</p>}
      {playlists.data !== undefined && playlists.data.items.length > 0 && (
        <ul className="youtube-row youtube-playlist-row" aria-label={t('youtube.playlists.title')}>
          {playlists.data.items.map((playlist) => (
            <li key={playlist.playlistId}>
              <Link to="/youtube/$libraryId/playlist/$playlistId" params={{ libraryId, playlistId: playlist.playlistId }} className="youtube-video-link">
                {playlist.thumbUrl !== null && <img src={playlist.thumbUrl} alt="" loading="lazy" referrerPolicy="no-referrer" width={320} height={180} />}
                <span className="youtube-video-title">{playlist.title}</span>
              </Link>
              <p className="youtube-video-meta">{t('youtube.playlists.count', { count: Number(playlist.itemCount) })}</p>
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}

/** A YouTube library `/youtube/$libraryId` from the caller's linked account (D164): subscriptions, new videos, playlists. */
export const YouTubeLibraryPage: (props: { readonly libraryId: string }) => ReactNode = ({ libraryId }) => {
  const { t } = useTranslation();
  const library = useYouTubeLibrary(libraryId);
  if (library.error !== null) {
    return (
      <section className="youtube-page">
        <PageHeader title={t('youtube.library.title')} />
        <ErrorText error={library.error} />
      </section>
    );
  }
  if (library.data === undefined) return <section className="youtube-page" aria-busy="true" />;
  const linked = library.data.state === 'active';
  return (
    <section className="youtube-page">
      <PageHeader title={library.data.name} lead={linked ? t('youtube.library.lead') : undefined} />
      {linked ? (
        <>
          <Subscriptions libraryId={libraryId} />
          <Feed libraryId={libraryId} />
          <Playlists libraryId={libraryId} />
        </>
      ) : (
        <LinkPrompt library={library.data} />
      )}
    </section>
  );
};
