import { Link, useNavigate } from '@tanstack/react-router';
import { useId, useState, type ReactNode, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { PageHeader, Tag } from '../ui/blocks';
import { ErrorText, Notice } from '../ui/forms';
import { formatDate } from '../ui/format';
import { IconButton } from '../ui/IconButton';
import { keepScroll } from '../ui/scroll';
import {
  useFollowChannels,
  useSetVideoState,
  useStartImport,
  useUnfollowChannel,
  useYouTubeChannels,
  useYouTubeFeed,
  useYouTubeImport,
  useYouTubeLibrary,
  type YouTubeChannelView,
  type YouTubeFollowResult,
  type YouTubeLibraryView,
  type YouTubeVideoView,
} from './api';
import { maxFollowInputs, parseChannelInputs } from './model';
import type { YouTubeLibrarySearch } from './search';
import './youtube.css';

const knownCode = /^youtube\.[a-z_]+$/u;

function useCodeText(): (code: string) => string {
  const { t } = useTranslation();
  return (code) => (knownCode.test(code) ? t(`errors.${code}`, { defaultValue: t('youtube.follow.failed') }) : t('youtube.follow.failed'));
}

function FollowFailures({ results }: { readonly results: readonly YouTubeFollowResult[] }) {
  const { t } = useTranslation();
  const codeText = useCodeText();
  const failed = results.filter((r) => r.code !== null);
  const followed = results.length - failed.length;
  return (
    <>
      {followed > 0 && <Notice>{t('youtube.follow.followed', { count: followed })}</Notice>}
      {failed.length > 0 && (
        <ul className="youtube-list youtube-failures" role="alert" aria-label={t('youtube.follow.failures')}>
          {failed.map((r) => (
            <li key={r.input}>
              <code>{r.input}</code>: {codeText(r.code ?? '')}
            </li>
          ))}
        </ul>
      )}
    </>
  );
}

function FollowForm({ library }: { readonly library: YouTubeLibraryView }) {
  const { t } = useTranslation();
  const id = useId();
  const [text, setText] = useState('');
  const follow = useFollowChannels(library.libraryId);
  const inputs = parseChannelInputs(text);
  const tooMany = inputs.length > maxFollowInputs;
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (inputs.length === 0 || tooMany) return;
    follow.mutate(inputs, {
      onSuccess: (results) => {
        setText(results.filter((r) => r.code !== null).map((r) => r.input).join('\n'));
      },
    });
  };
  return (
    <form className="youtube-follow" aria-label={t('youtube.follow.title')} onSubmit={submit}>
      <div className="field">
        <label htmlFor={id}>{t('youtube.follow.label')}</label>
        <textarea
          id={id}
          aria-describedby={`${id}-hint`}
          rows={3}
          value={text}
          onChange={(e) => { setText(e.target.value); }}
          placeholder="https://www.youtube.com/channel/UC…"
        />
        <p id={`${id}-hint`} className="hint">
          {library.handlesSupported ? t('youtube.follow.hintWithHandles') : t('youtube.follow.hintIdsOnly')}
        </p>
      </div>
      {tooMany && <p className="error" role="alert">{t('youtube.follow.tooMany', { max: maxFollowInputs })}</p>}
      <div className="actions">
        <IconButton icon="plus" label={t('youtube.follow.submit')} submit disabled={inputs.length === 0 || tooMany || follow.isPending} />
      </div>
      <ErrorText error={follow.error} />
      {follow.data !== undefined && <FollowFailures results={follow.data} />}
    </form>
  );
}

function ImportPanel({ library, importId }: { readonly library: YouTubeLibraryView; readonly importId: string }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const list = useYouTubeImport(importId);
  const channels = useYouTubeChannels(library.libraryId);
  const follow = useFollowChannels(library.libraryId);
  const [skipped, setSkipped] = useState<ReadonlySet<string>>(new Set());
  const followed = new Set((channels.data ?? []).map((c) => c.channelId));
  const close = () => {
    void navigate({ to: '/youtube/$libraryId', params: { libraryId: library.libraryId }, search: {}, replace: true, ...keepScroll });
  };
  const candidates = (list.data?.channels ?? []).filter((c) => !followed.has(c.channelId));
  const chosen = candidates.filter((c) => !skipped.has(c.channelId)).map((c) => c.channelId);
  const toggle = (channelId: string) => {
    setSkipped((current) => {
      const next = new Set(current);
      if (!next.delete(channelId)) next.add(channelId);
      return next;
    });
  };
  return (
    <section className="card youtube-import" aria-labelledby="youtube-import-title">
      <h3 id="youtube-import-title">{t('youtube.import.title')}</h3>
      <ErrorText error={list.error} />
      {list.data !== undefined && list.data.libraryId !== library.libraryId && <p className="error" role="alert">{t('youtube.import.otherLibrary')}</p>}
      {list.data?.libraryId === library.libraryId && (
        <>
          {candidates.length === 0 ? (
            <p>{t('youtube.import.nothingNew')}</p>
          ) : (
            <fieldset className="youtube-import-list">
              <legend>{t('youtube.import.choose', { count: candidates.length })}</legend>
              {candidates.map((c) => (
                <label key={c.channelId} className="choice">
                  <input type="checkbox" checked={!skipped.has(c.channelId)} onChange={() => { toggle(c.channelId); }} />
                  {c.title}
                </label>
              ))}
            </fieldset>
          )}
          <div className="actions">
            {candidates.length > 0 && (
              <button
                type="button"
                className="primary"
                disabled={chosen.length === 0 || follow.isPending || follow.isSuccess}
                onClick={() => { follow.mutate(chosen); }}
              >
                {t('youtube.import.follow', { count: chosen.length })}
              </button>
            )}
            <IconButton icon={follow.isSuccess || candidates.length === 0 ? 'check' : 'cross'} label={follow.isSuccess || candidates.length === 0 ? t('youtube.import.done') : t('youtube.import.discard')} onClick={close} />
          </div>
          <ErrorText error={follow.error} />
          {follow.data !== undefined && <FollowFailures results={follow.data} />}
        </>
      )}
    </section>
  );
}

function ChannelList({
  libraryId,
  channels,
  filter,
  onFilter,
}: {
  readonly libraryId: string;
  readonly channels: readonly YouTubeChannelView[];
  readonly filter: string | null;
  readonly onFilter: (channelId: string | null) => void;
}) {
  const { t } = useTranslation();
  const unfollow = useUnfollowChannel(libraryId);
  if (channels.length === 0) return <p>{t('youtube.channels.none')}</p>;
  return (
    <>
      <ul className="youtube-list youtube-channels" aria-label={t('youtube.channels.title')}>
        {channels.map((channel) => (
          <li key={channel.channelId} className={channel.channelId === filter ? 'is-current' : undefined}>
            <button
              type="button"
              className="link youtube-channel-name"
              aria-pressed={channel.channelId === filter}
              onClick={() => { onFilter(channel.channelId === filter ? null : channel.channelId); }}
            >
              {channel.title}
            </button>
            {channel.feedFailing && <Tag tone="warn">{t('youtube.channels.failing')}</Tag>}
            <IconButton
              icon="cross"
              tipAlign="end"
              label={t('youtube.channels.unfollow', { name: channel.title })}
              disabled={unfollow.isPending}
              onClick={() => {
                if (channel.channelId === filter) onFilter(null);
                unfollow.mutate(channel.channelId);
              }}
            />
          </li>
        ))}
      </ul>
      <ErrorText error={unfollow.error} />
    </>
  );
}

function VideoCard({ libraryId, video }: { readonly libraryId: string; readonly video: YouTubeVideoView }) {
  const { t, i18n } = useTranslation();
  const setState = useSetVideoState(libraryId);
  return (
    <li className={video.watched ? 'youtube-video is-watched' : 'youtube-video'}>
      <Link to="/youtube/$libraryId/watch/$videoId" params={{ libraryId, videoId: video.videoId }} className="youtube-video-link">
        {video.thumbUrl !== null && <img src={video.thumbUrl} alt="" loading="lazy" referrerPolicy="no-referrer" width={320} height={180} />}
        <span className="youtube-video-title">{video.title}</span>
      </Link>
      <p className="youtube-video-meta">
        {video.channelTitle} · {formatDate(video.publishedAt, i18n.language)}
      </p>
      <div className="youtube-video-state">
        {video.unavailable && <Tag tone="warn">{t('youtube.feed.unavailable')}</Tag>}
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

function Feed({ libraryId, channel, channelTitle }: { readonly libraryId: string; readonly channel: string | null; readonly channelTitle: string | null }) {
  const { t } = useTranslation();
  const feed = useYouTubeFeed(libraryId, channel);
  const videos = feed.data?.pages.flatMap((p) => p.items) ?? [];
  const title = channelTitle === null ? t('youtube.feed.title') : t('youtube.feed.titleFor', { name: channelTitle });
  return (
    <section className="youtube-feed" aria-labelledby="youtube-feed-title">
      <h3 id="youtube-feed-title">{title}</h3>
      <ErrorText error={feed.error} />
      {feed.isSuccess && videos.length === 0 && <p>{t('youtube.feed.empty')}</p>}
      {videos.length > 0 && (
        <ul className="youtube-list youtube-videos">
          {videos.map((video) => (
            <VideoCard key={video.videoId} libraryId={libraryId} video={video} />
          ))}
        </ul>
      )}
      {feed.hasNextPage && (
        <IconButton icon="chevronDown" label={t('youtube.feed.more')} disabled={feed.isFetchingNextPage} onClick={() => { void feed.fetchNextPage(); }} />
      )}
    </section>
  );
}

function ImportButton({ libraryId }: { readonly libraryId: string }) {
  const { t } = useTranslation();
  const start = useStartImport();
  return (
    <>
      <button type="button" disabled={start.isPending || start.isSuccess} onClick={() => { start.mutate(libraryId); }}>
        {t('youtube.import.start')}
      </button>
      <ErrorText error={start.error} />
    </>
  );
}

/** Channels and feed of a YouTube library `/youtube/$libraryId` (D155 (i)). */
export const YouTubeLibraryPage: (props: { readonly libraryId: string; readonly search: YouTubeLibrarySearch }) => ReactNode = ({
  libraryId,
  search,
}) => {
  const { t } = useTranslation();
  const codeText = useCodeText();
  const library = useYouTubeLibrary(libraryId);
  const channels = useYouTubeChannels(libraryId);
  const [filter, setFilter] = useState<string | null>(null);
  if (library.error !== null) {
    return (
      <section className="youtube-page">
        <PageHeader title={t('youtube.library.title')} />
        <ErrorText error={library.error} />
      </section>
    );
  }
  if (library.data === undefined) return <section className="youtube-page" aria-busy="true" />;
  const filterTitle = channels.data?.find((c) => c.channelId === filter)?.title ?? null;
  return (
    <section className="youtube-page">
      <PageHeader
        title={library.data.name}
        lead={t('youtube.library.lead')}
        actions={library.data.importAvailable ? <ImportButton libraryId={libraryId} /> : undefined}
      />
      {search.importError !== undefined && <p className="error" role="alert">{codeText(search.importError)}</p>}
      {search.import !== undefined && <ImportPanel key={search.import} library={library.data} importId={search.import} />}
      <div className="youtube-layout">
        <aside className="card youtube-side" aria-labelledby="youtube-channels-title">
          <h3 id="youtube-channels-title">{t('youtube.channels.title')}</h3>
          <ErrorText error={channels.error} />
          {channels.data !== undefined && (
            <ChannelList libraryId={libraryId} channels={channels.data} filter={filter} onFilter={setFilter} />
          )}
          <FollowForm library={library.data} />
        </aside>
        <Feed libraryId={libraryId} channel={filterTitle === null ? null : filter} channelTitle={filterTitle} />
      </div>
    </section>
  );
};
