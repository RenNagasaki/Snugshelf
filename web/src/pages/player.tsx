import { keepPreviousData, useQuery } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { formatRuntime } from '../item/detail/format';
import { Breadcrumbs } from '../item/detail/ItemDetailView';
import { itemSlotProps, useItemSlots } from '../item/slots';
import type { HlsLoader } from '../player/hls';
import { PlayAction } from '../player/PlayAction';
import { Player } from '../player/Player';
import type { NextTarget } from '../player/PlayerControls';
import { QueuePanel, useQueueCard } from '../player/queue';
import { nextInQueue, useQueueSources } from '../player/queueSources';
import type { ViewMode } from '../player/viewMode';
import { nextEntry, usePlaylist } from '../playlists/api';
import { ErrorText } from '../ui/forms';
import { itemDetailQuery, useItemDetail } from '../ui/itemDetail';
import '../player/player.css';
import { Skeleton, TitleBones } from '../ui/Skeleton';

/**
 * Wiedergabe `/play/$id` (Bereich `player`, Designvorlage „Player“): Navigationspfad, der Player aus `player/Player.tsx`
 * (eigene Bedienung, Ansichten Seite, Browser-Vollbild und Vollbild), darunter Folge, Titel als Überschrift (Name
 * „Playing …“, `browse.spec.ts` prüft ihn), Eckdaten, die Knöpfe des Slots `actions` ohne `PlayAction` (Merkregal,
 * Lieblingsregal, Playlist) und Inhalt, daneben in der Seitenansicht die Liste des Queue-Knopfs (Playlist oder Staffel).
 * Der Rückweg steht im Player. Mit `?playlist=` (D123) springt er am Ende zum nächsten Eintrag und nennt ihn vorab,
 * sonst führt „Als Nächstes“ im Player zur nächsten Folge der Staffel.
 * A new `id` keeps the previous item on screen until the next one loaded, so the stage and its view survive.
 * `fromStart` ("From start", `?start=0`) starts at 0 instead of the remembered position.
 */
export function PlayerPage({
  id,
  loadHls,
  playlist,
  fromStart = false,
}: {
  readonly id: string;
  readonly loadHls?: HlsLoader;
  readonly playlist?: string;
  readonly fromStart?: boolean;
}) {
  const { t } = useTranslation();
  const { api } = useServices();
  const item = useQuery({ ...itemDetailQuery(api, id), placeholderData: keepPreviousData });
  const list = usePlaylist(playlist);
  const season = useItemDetail(item.data?.kind === 'episode' ? item.data.parentId : null);
  const show = useItemDetail(season.data?.parentId ?? null);
  const { source: queue, season: seasonQueue } = useQueueSources(item.data, playlist);
  const [mode, setMode] = useState<ViewMode>('page');
  const queueCard = useQueueCard();
  const navigate = useNavigate();
  // Wer schon spielt, braucht keinen Abspielknopf: die übrigen Knöpfe der Detailseite (Regale, Playlist, …).
  const actions = useItemSlots().actions.filter((entry) => entry.Component !== PlayAction);
  if (item.isPending)
    return (
      <Skeleton>
        <TitleBones />
        <div className="bone media-thumb" />
      </Skeleton>
    );
  if (item.isError) return <ErrorText error={item.error} />;
  const data = item.data;
  const entry = list.data === undefined ? null : nextEntry(list.data, data.id);
  const playlistNext: NextTarget | null =
    entry === null || playlist === undefined ? null : { title: entry.item.title, go: () => void navigate({ to: '/play/$id', params: { id: entry.item.id }, search: { playlist } }) };
  const onEnded = playlistNext?.go;
  const nextEpisode = nextInQueue(seasonQueue);
  const episodeTarget = nextEpisode?.target ?? null;
  const next: NextTarget | null =
    playlistNext ?? (nextEpisode === null || episodeTarget === null ? null : { title: nextEpisode.title, go: () => void navigate({ to: '/play/$id', params: { id: episodeTarget.id } }) });
  const episodeLine =
    data.kind === 'episode' && data.parentIndexNumber !== null && data.indexNumber !== null
      ? t('player.seasonEpisode', { season: String(data.parentIndexNumber), episode: String(data.indexNumber) })
      : null;
  const subtitle = [show.data?.title ?? null, episodeLine].filter((x) => x !== null).join(' · ');
  const runtime = formatRuntime(t, data.runtimeSeconds);
  // Unvollständige DTOs in Tests: Felder können fehlen.
  const rating = data.contentRating ?? null;
  const summary = data.summary ?? null;
  return (
    <section className="player-page">
      <Breadcrumbs item={data} linkCurrent />
      <div className="player-layout">
        <div className="player-column">
          <Player
            item={data}
            heading={{ title: data.title, subtitle: subtitle === '' ? null : subtitle, back: { to: '/item/$id', params: { id: data.id } }, backLabel: t('player.back') }}
            next={next}
            queue={queue}
            queueCard={queueCard}
            onViewMode={setMode}
            fromStart={fromStart}
            {...(loadHls === undefined ? {} : { loadHls })}
            {...(onEnded === undefined ? {} : { onEnded })}
          />
          <div className="player-details">
            {episodeLine !== null && <span className="eyebrow">{episodeLine}</span>}
            <h2 className="page-title" aria-label={t('player.title', { title: data.title })}>
              {data.title}
            </h2>
            {(runtime !== null || rating !== null) && (
              <div className="player-tags">
                {runtime !== null && <span className="tag">{runtime}</span>}
                {rating !== null && <span className="tag">{rating}</span>}
              </div>
            )}
            {actions.length > 0 && (
              <div className="actions player-actions">
                {actions.map((entry) => (
                  <entry.Component key={entry.order} {...itemSlotProps(data)} />
                ))}
              </div>
            )}
            {summary !== null && <p className="player-summary">{summary}</p>}
            {entry !== null && <p className="player-next">{t('playlists.nextUp', { title: entry.item.title })}</p>}
          </div>
        </div>
        {queue !== null && mode === 'page' && <QueuePanel source={queue} variant="card" card={queueCard} />}
      </div>
    </section>
  );
}
