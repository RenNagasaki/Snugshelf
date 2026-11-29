import { Link, useNavigate } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { useChildren } from '../item/detail/Episodes';
import { formatRuntime } from '../item/detail/format';
import { Breadcrumbs } from '../item/detail/ItemDetailView';
import { useItemSlots } from '../item/slots';
import type { HlsLoader } from '../player/hls';
import { PlayAction } from '../player/PlayAction';
import { Player } from '../player/Player';
import type { NextTarget } from '../player/PlayerControls';
import { nextEntry, usePlaylist } from '../playlists/api';
import { ErrorText } from '../ui/forms';
import { Image } from '../ui/Image';
import { useItemDetail } from '../ui/itemDetail';
import type { ItemCard, ItemDetail } from '../ui/items';
import '../player/player.css';
import { Skeleton, TitleBones } from '../ui/Skeleton';

const nextUpCount = 4;

/** Die Folgen nach `item` in derselben Staffel (nach Nummer), leer bei Filmen. */
function useFollowingEpisodes(item: ItemDetail | undefined): readonly ItemCard[] {
  const season = item?.kind === 'episode' ? item.parentId : null;
  const children = useChildren(season ?? '', season !== null);
  if (item === undefined || season === null || item.indexNumber === null) return [];
  const current = Number(item.indexNumber);
  return (children.data ?? [])
    .filter((e) => e.indexNumber !== null && Number(e.indexNumber) > current)
    .sort((a, b) => Number(a.indexNumber) - Number(b.indexNumber));
}

/** „Als Nächstes“ neben dem Player (Designvorlage „Player – Normalbild“): die nächsten Folgen der Staffel. */
function NextEpisodes({ episodes, season }: { readonly episodes: readonly ItemCard[]; readonly season: string | null }) {
  const { t } = useTranslation();
  if (episodes.length === 0) return null;
  return (
    <aside className="card player-next-up" aria-labelledby="player-next-up">
      <div className="player-next-head">
        <h3 id="player-next-up">{t('player.nextUp')}</h3>
        {season !== null && <span className="muted">{season}</span>}
      </div>
      <ul>
        {episodes.slice(0, nextUpCount).map((e) => {
          const runtime = formatRuntime(t, e.runtimeSeconds);
          const meta = [e.userState.watched ? t('item.watched') : null, runtime].filter((x) => x !== null).join(' · ');
          return (
            <li key={e.id}>
              <Link to="/item/$id" params={{ id: e.id }} className="player-next-link">
                <span className="player-next-title">
                  {e.indexNumber !== null && t('item.episodeNumbered', { n: String(e.indexNumber) })}
                  {e.title}
                </span>
                <span className="player-next-still">
                  <Image image={e.poster} alt="" ratio="thumb" sizes="6rem" fallbackTitle={e.title} />
                </span>
                {meta !== '' && <span className="player-next-meta">{meta}</span>}
              </Link>
            </li>
          );
        })}
      </ul>
    </aside>
  );
}

/**
 * Wiedergabe `/play/$id` (Bereich `player`, Designvorlage „Player“): Navigationspfad, der Player aus `player/Player.tsx`
 * (eigene Bedienung, Ansichten Seite, Browser-Vollbild und Vollbild), darunter Folge, Titel als Überschrift (Name
 * „Playing …“, `browse.spec.ts` prüft ihn), Eckdaten, die Knöpfe des Slots `actions` ohne `PlayAction` (Merkregal,
 * Lieblingsregal, Playlist) und Inhalt, daneben „Als Nächstes“. Der Rückweg steht im Player.
 * Mit `?playlist=` (D123) springt er am Ende zum nächsten Eintrag und nennt ihn vorab, sonst führt „Als Nächstes“ im
 * Player zur nächsten Folge der Staffel.
 */
export function PlayerPage({ id, loadHls, playlist }: { readonly id: string; readonly loadHls?: HlsLoader; readonly playlist?: string }) {
  const { t } = useTranslation();
  const item = useItemDetail(id);
  const list = usePlaylist(playlist);
  const season = useItemDetail(item.data?.kind === 'episode' ? item.data.parentId : null);
  const show = useItemDetail(season.data?.parentId ?? null);
  const following = useFollowingEpisodes(item.data);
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
  const entry = list.data === undefined ? null : nextEntry(list.data, id);
  const playlistNext: NextTarget | null =
    entry === null || playlist === undefined ? null : { title: entry.item.title, go: () => void navigate({ to: '/play/$id', params: { id: entry.item.id }, search: { playlist } }) };
  const onEnded = playlistNext?.go;
  const firstFollowing = following[0];
  const next: NextTarget | null =
    playlistNext !== null
      ? playlistNext
      : firstFollowing !== undefined
        ? { title: firstFollowing.title, go: () => void navigate({ to: '/play/$id', params: { id: firstFollowing.id } }) }
        : null;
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
            heading={{ title: data.title, subtitle: subtitle === '' ? null : subtitle, backTo: id }}
            next={next}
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
                  <entry.Component key={entry.order} item={data} />
                ))}
              </div>
            )}
            {summary !== null && <p className="player-summary">{summary}</p>}
            {entry !== null && <p className="player-next">{t('playlists.nextUp', { title: entry.item.title })}</p>}
          </div>
        </div>
        <NextEpisodes episodes={following} season={season.data?.title ?? null} />
      </div>
    </section>
  );
}
