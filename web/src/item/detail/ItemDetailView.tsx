import { Link } from '@tanstack/react-router';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Image } from '../../ui/Image';
import { PageBackdrop } from '../../ui/PageBackdrop';
import { PersonCard } from '../../ui/PersonCard';
import { ItemThemeMusic } from '../../ui/ThemeMusic';
import { useItemDetail } from '../../ui/itemDetail';
import { useLibraries } from '../../ui/libraries';
import type { ItemDetail } from '../../ui/items';
import { EpisodeList, SeasonPicker } from './Episodes';
import { episodeCode, formatResolution, formatRuntime, imageOf, listOf } from './format';
import './detail.css';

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

/** Rücklink aufs Regal (Vorlage: „← Regal · Filme“), nur bei Film und Serie; Staffel und Folge haben die Brotkrumen. */
function BackToShelf({ libraryId }: { readonly libraryId: string }) {
  const libraries = useLibraries();
  const name = libraries.data?.find((l) => l.id === libraryId)?.name;
  if (name === undefined) return null;
  return (
    <Link to="/library/$id" params={{ id: libraryId }} className="back-link">
      {name}
    </Link>
  );
}

/** Eckdaten als Beschreibungsliste, nur vorhandene Werte. */
function Facts({ item }: { readonly item: ItemDetail }) {
  const { t } = useTranslation();
  const facts: [string, ReactNode][] = [];
  const code = item.kind === 'episode' ? episodeCode(item) : null;
  if (code !== null) facts.push([t('item.episode'), code]);
  if (item.year !== null) facts.push([t('item.year'), String(item.year)]);
  const runtime = formatRuntime(t, item.runtimeSeconds);
  if (runtime !== null) facts.push([t('item.runtime'), runtime]);
  if (item.contentRating !== null) facts.push([t('item.contentRating'), item.contentRating]);
  if (item.rating !== null) facts.push([t('item.rating'), t('item.ratingValue', { value: String(item.rating) })]);
  const genres = listOf(item.genres);
  if (genres.length > 0) facts.push([t('item.genres'), genres.join(', ')]);
  if (facts.length === 0) return null;
  return (
    <dl className="facts">
      {facts.map(([label, value]) => (
        <div key={label}>
          <dt>{label}</dt>
          <dd>{value}</dd>
        </div>
      ))}
    </dl>
  );
}

/** Besetzung als Fotoreihe nach Relevanz (D124, bei Episoden erst die Serie, dann Gäste), darunter der Stab als Liste. */
function Credits({ item }: { readonly item: ItemDetail }) {
  const { t } = useTranslation();
  const credits = listOf(item.credits);
  if (credits.length === 0) return null;
  const cast = credits.filter((c) => c.kind === 'actor');
  const crew = credits.filter((c) => c.kind !== 'actor');
  return (
    <section className="credits" aria-labelledby="item-credits">
      <h3 id="item-credits">{t('item.credits')}</h3>
      {cast.length > 0 && (
        <ul className="person-row" aria-label={t('item.cast')}>
          {cast.map((c, i) => (
            <li key={`${c.personId}-${String(i)}`}>
              <PersonCard id={c.personId} name={c.name} photoUrl={c.photoUrl} detail={c.role} />
            </li>
          ))}
        </ul>
      )}
      {crew.length > 0 && (
        <ul className="crew" aria-label={t('item.crew')}>
          {crew.map((c, i) => (
            <li key={`${c.name}-${String(i)}`}>
              {c.name} ({t(`item.creditKinds.${c.kind}`)})
            </li>
          ))}
        </ul>
      )}
    </section>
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
 * Inhalt der Detailseite (Plan `m2-browse`): Hintergrund, Poster, Titel, Eckdaten, Inhalt, Besetzung, Versionen; bei
 * Serien die Staffel-Tabs, bei Staffeln die Episodenliste. `actions` und `panels` sind die Slots der Seite
 * (`item/slots.ts`), die Seite reicht sie gerendert herein.
 */
export function ItemDetailView({ item, actions, panels }: { readonly item: ItemDetail; readonly actions: ReactNode; readonly panels: ReactNode }) {
  const { t } = useTranslation();
  const backdrop = imageOf(item.images, 'backdrop');
  const poster = imageOf(item.images, 'poster') ?? (item.kind === 'episode' ? imageOf(item.images, 'thumb') : null);
  return (
    <article className="item-page">
      <Breadcrumbs item={item} />
      {(item.kind === 'movie' || item.kind === 'show') && <BackToShelf libraryId={item.libraryId} />}
      <PageBackdrop image={backdrop ?? imageOf(item.images, 'poster')} />
      <ItemThemeMusic url={item.themeUrl} />
      <div className="item-head">
        {poster !== null && (
          <div className={poster.kind === 'thumb' ? 'item-poster item-poster-wide' : 'item-poster'}>
            <Image image={poster} alt={t('item.posterOf', { title: item.title })} ratio={poster.kind === 'thumb' ? 'thumb' : 'poster'} sizes="12rem" />
          </div>
        )}
        <div className="item-main">
          <p className="eyebrow">{t(`item.kinds.${item.kind}`)}</p>
          <h2>{item.title}</h2>
          {item.originalTitle !== null && item.originalTitle !== item.title && (
            <p className="item-original">{item.originalTitle}</p>
          )}
          <Facts item={item} />
          {item.summary !== null && item.summary !== '' && <p className="item-summary">{item.summary}</p>}
          {actions}
        </div>
      </div>
      {item.kind === 'show' && <SeasonPicker showId={item.id} />}
      {item.kind === 'season' && (
        <section aria-labelledby="item-episodes">
          <h3 id="item-episodes">{t('item.episodes')}</h3>
          <EpisodeList seasonId={item.id} label={t('item.episodesOf', { season: item.title })} />
        </section>
      )}
      <Credits item={item} />
      <Versions item={item} />
      {panels}
    </article>
  );
}
