import { Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { BackLink } from '../../detail/BackLink';
import { DetailLayout, type DetailFact } from '../../detail/DetailLayout';
import { tmdbRatingFact } from '../../detail/facts';
import { ProgressBar } from '../../ui/blocks';
import { Image } from '../../ui/Image';
import { ItemThemeMusic } from '../../ui/ThemeMusic';
import { useItemDetail } from '../../ui/itemDetail';
import type { ItemDetail } from '../../ui/items';
import { itemSlotProps } from '../slots';
import { EpisodeList, SeasonPicker } from './Episodes';
import { useItemExtras } from './extras';
import { episodeCode, formatResolution, formatRuntime, imageOf, listOf } from './format';
import { targetCaption, targetPercent, usePlayTarget } from './playTarget';

/** Ein Eltern-Item für die Brotkrumen (dieselbe Abfrage wie seine Detailseite). */
const useParent = useItemDetail;

/** Brotkrumen Serie → Staffel → Episode, nur bei Staffel und Episode. `linkCurrent`: auch das Item selbst als Link (Player). */
export function Breadcrumbs({ item, linkCurrent = false }: { readonly item: ItemDetail; readonly linkCurrent?: boolean }) {
  const { t } = useTranslation();
  const nested = item.kind === 'season' || item.kind === 'episode';
  const parent = useParent(nested ? item.parentId : null);
  const show = useParent(item.kind === 'episode' ? parent.data?.parentId : null);
  if (!nested) return null;
  const crumbs: { id: string; title: string }[] = [];
  if (item.kind === 'episode' && show.data !== undefined) crumbs.push({ id: show.data.id, title: show.data.title });
  if (parent.data !== undefined) crumbs.push({ id: parent.data.id, title: parent.data.title });
  return (
    <nav aria-label={t('item.breadcrumbs')} className="breadcrumbs">
      <ol>
        {crumbs.map((c) => (
          <li key={c.id}>
            <Link to="/item/$id" params={{ id: c.id }}>
              {c.title}
            </Link>
          </li>
        ))}
        {linkCurrent ? (
          <li>
            <Link to="/item/$id" params={{ id: item.id }}>
              {item.title}
            </Link>
          </li>
        ) : (
          <li aria-current="page">{item.title}</li>
        )}
      </ol>
    </nav>
  );
}

/** Versionen nur als Liste (Name, Auflösung, HDR). Auswahl und Wiedergabe kommen mit M3. */
function Versions({ item }: { readonly item: ItemDetail }) {
  const { t } = useTranslation();
  const versions = listOf(item.versions);
  if (versions.length === 0) return null;
  return (
    <section aria-labelledby="item-versions">
      <h3 id="item-versions">{t('item.versions')}</h3>
      <table className="versions">
        <thead>
          <tr>
            <th scope="col">{t('item.versionName')}</th>
            <th scope="col">{t('item.resolution')}</th>
            <th scope="col">{t('item.hdr')}</th>
          </tr>
        </thead>
        <tbody>
          {versions.map((v, i) => (
            <tr key={v.id}>
              <th scope="row">{v.name ?? t('item.versionNumber', { n: i + 1 })}</th>
              <td>{formatResolution(v.width, v.height) ?? '–'}</td>
              <td>{v.videoRange ?? '–'}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </section>
  );
}

/**
 * Poster column of the hero: the poster, below it the progress of the play target and, for a show or season, its season
 * and episode (Feedback J scope 9). Without poster and target information nothing.
 */
function PosterColumn({ item }: { readonly item: ItemDetail }) {
  const { t } = useTranslation();
  const target = usePlayTarget(item.id).data;
  const poster = imageOf(item.images, 'poster') ?? (item.kind === 'episode' ? imageOf(item.images, 'thumb') : null);
  const percent = target === undefined ? null : targetPercent(target);
  const caption = target === undefined ? null : targetCaption(t, item.kind, target);
  if (poster === null && percent === null && caption === null) return null;
  const wide = poster?.kind === 'thumb';
  return (
    <div className={wide ? 'item-poster item-poster-wide' : 'item-poster'}>
      {poster !== null && <Image image={poster} alt={t('item.posterOf', { title: item.title })} ratio={wide ? 'thumb' : 'poster'} sizes="12rem" />}
      {percent !== null && <ProgressBar className="item-poster-progress" percent={percent} label={t('cards.progress', { percent })} />}
      {caption !== null && <p className="item-play-target">{caption}</p>}
    </div>
  );
}

/**
 * Detailseite eines Items auf dem gemeinsamen Layout (D155 (11), `detail/DetailLayout`): Film und Serie mit Rücklink,
 * Trailern, Bildern und TMDB-Bewertung aus `GET /items/{id}/extras`; Serien mit Staffel-Auswahl, Staffeln mit
 * Episodenliste, Staffel und Folge mit Brotkrumen; dazu Versionen, Titelmusik und die Slots der Seite.
 */
export function ItemDetailView({ item }: { readonly item: ItemDetail }) {
  const { t, i18n } = useTranslation();
  const extras = useItemExtras(item).data;
  const topLevel = item.kind === 'movie' || item.kind === 'show';
  const backdrop = imageOf(item.images, 'backdrop');
  const credits = listOf(item.credits);

  const facts: DetailFact[] = [];
  const code = item.kind === 'episode' ? episodeCode(item) : null;
  if (code !== null) facts.push({ label: t('item.episode'), value: code });
  if (item.year !== null) facts.push({ label: t('item.year'), value: String(item.year) });
  const runtime = formatRuntime(t, item.runtimeSeconds);
  if (runtime !== null) facts.push({ label: t('item.runtime'), value: runtime });
  if (item.contentRating !== null) facts.push({ label: t('item.contentRating'), value: item.contentRating });
  const tmdbRating = extras === undefined ? null : tmdbRatingFact(t, i18n.language, extras.rating, extras.voteCount);
  if (tmdbRating !== null) facts.push(tmdbRating);
  else if (item.rating !== null) facts.push({ label: t('item.rating'), value: t('item.ratingValue', { value: String(item.rating) }) });
  const genres = listOf(item.genres);
  if (genres.length > 0) facts.push({ label: t('item.genres'), value: genres.join(', ') });

  return (
    <DetailLayout
      variant="item"
      slotProps={itemSlotProps(item)}
      nav={topLevel ? <BackLink fallback={{ to: '/library/$id', libraryId: item.libraryId }} /> : <Breadcrumbs item={item} />}
      backdrop={backdrop ?? imageOf(item.images, 'poster')}
      extras={<ItemThemeMusic url={item.themeUrl} />}
      poster={<PosterColumn item={item} />}
      eyebrow={t(`item.kinds.${item.kind}`)}
      title={item.title}
      originalTitle={item.originalTitle}
      facts={facts}
      summary={item.summary}
      trailers={extras?.trailers ?? []}
      trailerThumb={extras?.gallery.find((g) => g.kind === 'backdrop')?.thumbUrl ?? null}
      gallery={extras?.gallery ?? []}
      cast={credits.filter((c) => c.kind === 'actor')}
      crew={credits.filter((c) => c.kind !== 'actor')}
      seasons={
        item.kind === 'show' ? (
          <SeasonPicker showId={item.id} />
        ) : item.kind === 'season' ? (
          <section aria-labelledby="item-episodes">
            <h3 id="item-episodes">{t('item.episodes')}</h3>
            <EpisodeList seasonId={item.id} label={t('item.episodesOf', { season: item.title })} />
          </section>
        ) : null
      }
      sections={<Versions item={item} />}
      footer={
        extras !== undefined && (extras.trailers.length > 0 || extras.gallery.length > 0) && <p className="discover-source">{t('discover.detail.source')}</p>
      }
    />
  );
}
