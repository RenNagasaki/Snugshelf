import { useQuery } from '@tanstack/react-query';
import type { TFunction } from 'i18next';
import { Link } from '@tanstack/react-router';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useServices } from '../../app/context';
import { ProgressBar } from '../../ui/blocks';
import { ErrorText } from '../../ui/forms';
import { itemChildrenQuery } from '../../ui/itemDetail';
import type { ItemCard } from '../../ui/items';
import { watchedPercent } from '../../ui/format';
import { Image } from '../../ui/Image';
import { PreviewFrames, usePreview } from '../../ui/PreviewSlideshow';
import { episodeCode, formatRuntime } from './format';
import { openSeasonOf, usePlayTarget } from './playTarget';
import { Skeleton, TileBones } from '../../ui/Skeleton';

/** Kinder eines Items unter dem gemeinsamen Schlüssel (`itemChildrenQuery`), damit Events sie treffen. */
export function useChildren(id: string, enabled = true) {
  const { api } = useServices();
  return useQuery({ ...itemChildrenQuery(api, id), enabled });
}

/**
 * Kachel einer Episode: Vorschaubild mit Laufzeit unten rechts und Gesehen-Marke oben rechts, darunter der Titel (D121).
 * Der Titel steht im DOM vorn, damit der Name des Links mit ihm beginnt, und wird per CSS unter das Bild gesetzt.
 */
function EpisodeTile({ episode }: { readonly episode: ItemCard }) {
  const { t } = useTranslation();
  const runtime = formatRuntime(t, episode.runtimeSeconds);
  const state = episode.userState;
  const percent = state.watched || Number(state.positionTicks) <= 0 ? null : watchedPercent(state.positionTicks, episode.runtimeSeconds);
  const number = episode.indexNumber === null ? null : String(episode.indexNumber);
  const preview = usePreview(episode.id);
  return (
    <li className="episode-tile" {...preview.handlers}>
      <Link to="/item/$id" params={{ id: episode.id }} className="episode-link">
        <span className="episode-title">
          {number !== null && <span className="episode-number">{t('item.episodeNumbered', { n: number })}</span>}
          {episode.title}
        </span>
        <span className="episode-still">
          <Image image={episode.poster} alt="" ratio="thumb" sizes="(min-width: 60rem) 18rem, 50vw" fallbackTitle={episodeCode(episode) ?? episode.title} />
          <PreviewFrames urls={preview.urls} frame={preview.frame} />
          {runtime !== null && <span className="episode-runtime">{runtime}</span>}
          {state.watched && (
            <span className="episode-watched" title={t('item.watched')}>
              <span aria-hidden="true">✓</span>
              <span className="sr-only">{t('item.watched')}</span>
            </span>
          )}
          {percent !== null && <ProgressBar className="episode-progress" percent={percent} label={t('cards.progress', { percent })} />}
        </span>
      </Link>
    </li>
  );
}

/** Skelett der Episodenliste (D128 Stufe 3). */
function EpisodesSkeleton() {
  return (
    <Skeleton>
      <TileBones />
    </Skeleton>
  );
}

/** Episoden einer Staffel als Kacheln (D121), Link je Episode, Reihenfolge des Servers. */
export function EpisodeList({ seasonId, label }: { readonly seasonId: string; readonly label: string }) {
  const { t } = useTranslation();
  const episodes = useChildren(seasonId);
  if (episodes.isPending) return <EpisodesSkeleton />;
  if (episodes.isError) return <ErrorText error={episodes.error} />;
  if (episodes.data.length === 0) return <p>{t('item.noEpisodes')}</p>;
  return (
    <ul className="episode-grid" aria-label={label}>
      {episodes.data.map((e: ItemCard) => (
        <EpisodeTile key={e.id} episode={e} />
      ))}
    </ul>
  );
}

/** Titel einer Staffel im Tab: Titel aus den Metadaten, sonst „Staffel n“. */
function seasonLabel(t: TFunction, season: ItemCard): string {
  return season.title.trim() !== '' ? season.title : t('item.seasonLabel', { n: String(season.indexNumber ?? '') });
}

/**
 * Staffelwahl einer Serie als Auswahlliste, darunter die Episoden der gewählten Staffel. Starts at the season the play
 * target names (`openSeasonId`, also from a 409 body), else the first; the user's choice wins afterwards.
 */
export function SeasonPicker({ showId }: { readonly showId: string }) {
  const { t } = useTranslation();
  const seasons = useChildren(showId);
  const target = usePlayTarget(showId);
  const [selected, setSelected] = useState<string | null>(null);
  if (seasons.isPending || target.isPending) return <EpisodesSkeleton />;
  if (seasons.isError) return <ErrorText error={seasons.error} />;
  const list = seasons.data;
  const wanted = selected ?? openSeasonOf(target);
  const current = list.find((s) => s.id === wanted) ?? list[0];
  if (current === undefined) return <p>{t('item.noSeasons')}</p>;
  return (
    <section className="seasons" aria-labelledby="item-seasons">
      <div className="seasons-head">
        <h3 id="item-seasons">{t('item.seasonsAndEpisodes')}</h3>
        {list.length > 1 && (
          <label className="season-select">
            <span className="sr-only">{t('item.season')}</span>
            <select
              value={current.id}
              onChange={(event) => {
                setSelected(event.target.value);
              }}
            >
              {list.map((season) => (
                <option key={season.id} value={season.id}>
                  {seasonLabel(t, season)}
                </option>
              ))}
            </select>
          </label>
        )}
      </div>
      <div className="season-panel">
        <EpisodeList key={current.id} seasonId={current.id} label={t('item.episodesOf', { season: seasonLabel(t, current) })} />
      </div>
    </section>
  );
}
