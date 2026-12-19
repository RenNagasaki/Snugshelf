import type { TFunction } from 'i18next';
import { useMemo } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../api/problem';
import { useChildren } from '../item/detail/Episodes';
import { formatRuntime } from '../item/detail/format';
import { usePlaylist } from '../playlists/api';
import { useErrorText } from '../ui/forms';
import { useItemDetail } from '../ui/itemDetail';
import type { ItemCard, ItemDetail } from '../ui/items';
import type { QueueEntry, QueueSource } from './queue';

export interface PlaylistQueue {
  readonly source: QueueSource | null;
  /** The playlist answered 404: the caller falls back to the next source. */
  readonly notFound: boolean;
}

function entryMeta(t: TFunction, card: ItemCard, withShow: boolean): string {
  return [withShow && card.kind === 'episode' ? card.showTitle : null, formatRuntime(t, card.runtimeSeconds), card.userState.watched ? t('player.queue.watched') : null]
    .filter((x) => x !== null && x !== '')
    .join(' · ');
}

/** The playlist `?playlist=` in its order; current = the first occurrence of `itemId`, none when it is not in it. */
export function usePlaylistQueue(playlistId: string | undefined, itemId: string): PlaylistQueue {
  const { t } = useTranslation();
  const errorText = useErrorText();
  const list = usePlaylist(playlistId);
  const data = list.data;
  const notFound = list.error instanceof ApiError && list.error.problem.status === 404;
  const error = list.error === null || notFound ? null : errorText(list.error);
  return useMemo<PlaylistQueue>(() => {
    if (playlistId === undefined) return { source: null, notFound: false };
    if (notFound) return { source: null, notFound: true };
    if (error !== null) {
      const label = t('player.queue.playlist');
      return { source: { kind: 'playlist', buttonLabel: label, eyebrow: label, name: label, sub: '', entries: [], actions: [], error }, notFound: false };
    }
    if (data === undefined) return { source: null, notFound: false };
    const current = data.entries.findIndex((e) => e.item.id === itemId);
    const entries = data.entries.map<QueueEntry>((e, index) => ({
      key: e.entryId,
      number: String(index + 1),
      title: e.item.title,
      meta: entryMeta(t, e.item, true),
      image: e.item.poster,
      state: current < 0 ? 'upcoming' : index === current ? 'current' : index < current ? 'past' : 'upcoming',
      target: { id: e.item.id, playlist: playlistId },
    }));
    return {
      source: {
        kind: 'playlist',
        buttonLabel: t('player.queue.playlist'),
        eyebrow: t('player.queue.playlist'),
        name: data.name,
        sub: t('player.queue.titles', { count: entries.length }),
        entries,
        actions: [],
      },
      notFound: false,
    };
  }, [playlistId, itemId, data, notFound, error, t]);
}

const episodeNumber = (card: Pick<ItemCard, 'indexNumber'>): number | null => (card.indexNumber === null ? null : Number(card.indexNumber));

/** Episodes of a season by number, episodes without a number last (stable otherwise). */
export function sortEpisodes(cards: readonly ItemCard[]): ItemCard[] {
  return [...cards].sort((a, b) => {
    const x = episodeNumber(a);
    const y = episodeNumber(b);
    if (x === null || y === null) return x === y ? 0 : x === null ? 1 : -1;
    return x - y;
  });
}

/** Every episode of the season of `item` (an episode); null for anything else and while it loads. */
export function useSeasonQueue(item: ItemDetail | undefined): QueueSource | null {
  const { t } = useTranslation();
  const errorText = useErrorText();
  const seasonId = item?.kind === 'episode' ? item.parentId : null;
  const children = useChildren(seasonId ?? '', seasonId !== null);
  const season = useItemDetail(seasonId);
  const show = useItemDetail(season.data?.parentId ?? null);
  const itemId = item?.id;
  const currentNumber = item === undefined ? null : episodeNumber(item);
  const data = children.data;
  const error = children.error === null ? null : errorText(children.error);
  const seasonTitle = season.data?.title;
  const showTitle = show.data?.title;
  return useMemo(() => {
    if (seasonId === null) return null;
    const label = t('player.queue.season');
    const head = { kind: 'season' as const, buttonLabel: label, eyebrow: showTitle ?? label, name: seasonTitle ?? label, actions: [] };
    if (error !== null) return { ...head, sub: '', entries: [], error };
    if (data === undefined) return null;
    const entries = sortEpisodes(data).map<QueueEntry>((e) => {
      const n = episodeNumber(e);
      return {
        key: e.id,
        number: n === null ? null : String(n),
        title: e.title,
        meta: entryMeta(t, e, false),
        image: e.poster,
        state: e.id === itemId ? 'current' : n !== null && currentNumber !== null && n < currentNumber ? 'past' : 'upcoming',
        target: { id: e.id },
      };
    });
    return { ...head, sub: t('player.queue.episodes', { count: entries.length }), entries };
  }, [seasonId, itemId, currentNumber, data, error, seasonTitle, showTitle, t]);
}

/** Source of the queue button: the playlist (unless it answers 404), else the season, else none. */
export function useQueue(item: ItemDetail | undefined, playlistId: string | undefined): QueueSource | null {
  return useQueueSources(item, playlistId).source;
}

/** `useQueue` plus the season source on its own, for "Up next" without a second season query. */
export function useQueueSources(item: ItemDetail | undefined, playlistId: string | undefined): { readonly source: QueueSource | null; readonly season: QueueSource | null } {
  const playlist = usePlaylistQueue(playlistId, item?.id ?? '');
  const season = useSeasonQueue(item);
  return { source: playlistId !== undefined && !playlist.notFound ? playlist.source : season, season };
}

/** The pickable entry after the current one, e.g. the next episode for "Up next". */
export function nextInQueue(source: QueueSource | null): QueueEntry | null {
  if (source === null) return null;
  const index = source.entries.findIndex((e) => e.state === 'current');
  if (index < 0) return null;
  return source.entries.slice(index + 1).find((e) => e.target !== null) ?? null;
}
