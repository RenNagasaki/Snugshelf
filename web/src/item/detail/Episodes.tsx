import { useQuery } from '@tanstack/react-query';
import type { TFunction } from 'i18next';
import { Link } from '@tanstack/react-router';
import { useId, useRef, useState, type KeyboardEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../../api/client';
import { useServices } from '../../app/context';
import { ErrorText } from '../../ui/forms';
import { itemKeys, type ItemCard } from '../../ui/items';
import { rowTarget } from '../../browse/keyboard';
import { watchedPercent } from '../../ui/format';
import { Image } from '../../ui/Image';
import { PreviewFrames, usePreview } from '../../ui/PreviewSlideshow';
import { formatRuntime } from './format';

/** Kinder eines Items (`GET /items/{id}/children`) unter dem gemeinsamen Schlüssel, damit Events sie treffen. */
export function useChildren(id: string, enabled = true) {
  const { api } = useServices();
  return useQuery({
    queryKey: itemKeys.children(id),
    enabled,
    queryFn: async () => unwrap(await api.GET('/api/v1/items/{id}/children', { params: { path: { id } } })),
  });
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
          <Image image={episode.poster} alt="" ratio="thumb" sizes="(min-width: 60rem) 18rem, 50vw" />
          <PreviewFrames urls={preview.urls} frame={preview.frame} />
          {runtime !== null && <span className="episode-runtime">{runtime}</span>}
          {state.watched && (
            <span className="episode-watched" title={t('item.watched')}>
              <span aria-hidden="true">✓</span>
              <span className="sr-only">{t('item.watched')}</span>
            </span>
          )}
          {percent !== null && <progress className="episode-progress" max={100} value={percent} aria-label={t('cards.progress', { percent })} />}
        </span>
      </Link>
    </li>
  );
}

/** Episoden einer Staffel als Kacheln (D121), Link je Episode, Reihenfolge des Servers. */
export function EpisodeList({ seasonId, label }: { readonly seasonId: string; readonly label: string }) {
  const { t } = useTranslation();
  const episodes = useChildren(seasonId);
  if (episodes.isPending) return <p>{t('app.loading')}</p>;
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
 * Staffel-Tabs einer Serie (WAI-ARIA Tabs): Pfeile wechseln den Tab, ein Tab-Halt. Das Panel zeigt die Episoden der
 * gewählten Staffel und verlinkt die Staffelseite.
 */
export function SeasonTabs({ showId }: { readonly showId: string }) {
  const { t } = useTranslation();
  const seasons = useChildren(showId);
  const [selected, setSelected] = useState(0);
  const tabs = useRef<(HTMLButtonElement | null)[]>([]);
  const id = useId();
  if (seasons.isPending) return <p>{t('app.loading')}</p>;
  if (seasons.isError) return <ErrorText error={seasons.error} />;
  const list = seasons.data;
  if (list.length === 0) return <p>{t('item.noSeasons')}</p>;
  const index = Math.min(selected, list.length - 1);
  const current = list[index];
  const onKeyDown = (event: KeyboardEvent<HTMLButtonElement>) => {
    const next = rowTarget(event.key, index, list.length);
    if (next === null) return;
    event.preventDefault();
    setSelected(next);
    tabs.current[next]?.focus();
  };
  return (
    <section className="seasons" aria-labelledby={`${id}-title`}>
      <h3 id={`${id}-title`}>{t('item.seasons')}</h3>
      <div role="tablist" aria-labelledby={`${id}-title`} className="season-tabs">
        {list.map((season, i) => (
          <button
            key={season.id}
            ref={(node) => {
              tabs.current[i] = node;
            }}
            type="button"
            role="tab"
            id={`${id}-tab-${String(i)}`}
            aria-selected={i === index}
            aria-controls={`${id}-panel`}
            tabIndex={i === index ? 0 : -1}
            onClick={() => {
              setSelected(i);
            }}
            onKeyDown={onKeyDown}
          >
            {seasonLabel(t, season)}
          </button>
        ))}
      </div>
      {current !== undefined && (
        <div role="tabpanel" id={`${id}-panel`} aria-labelledby={`${id}-tab-${String(index)}`} className="season-panel">
          <p>
            <Link to="/item/$id" params={{ id: current.id }}>
              {t('item.openSeason', { season: seasonLabel(t, current) })}
            </Link>
          </p>
          <EpisodeList key={current.id} seasonId={current.id} label={t('item.episodesOf', { season: seasonLabel(t, current) })} />
        </div>
      )}
    </section>
  );
}
