import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../../api/client';
import { useServices } from '../../app/context';
import { Image } from '../../ui/Image';
import { itemKeys, type ItemDetail } from '../../ui/items';
import { EpisodeList, SeasonTabs } from './Episodes';
import { episodeCode, formatResolution, formatRuntime, imageOf, listOf } from './format';
import './detail.css';

/** Ein Eltern-Item für die Brotkrumen (dieselbe Abfrage wie seine Detailseite). */
function useParent(id: string | null | undefined) {
  const { api } = useServices();
  return useQuery({
    queryKey: itemKeys.detail(id ?? ''),
    enabled: typeof id === 'string',
    queryFn: async () => unwrap(await api.GET('/api/v1/items/{id}', { params: { path: { id: id ?? '' } } })),
  });
}

/** Brotkrumen Serie → Staffel → Episode, nur bei Staffel und Episode. */
function Breadcrumbs({ item }: { readonly item: ItemDetail }) {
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
        <li aria-current="page">{item.title}</li>
      </ol>
    </nav>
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

/** Besetzung und Stab aus `credits` (Darsteller mit Rolle). */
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
        <ul aria-label={t('item.cast')}>
          {cast.map((c, i) => (
            <li key={`${c.name}-${String(i)}`}>{c.role === null || c.role === '' ? c.name : t('item.asRole', { name: c.name, role: c.role })}</li>
          ))}
        </ul>
      )}
      {crew.length > 0 && (
        <ul aria-label={t('item.crew')}>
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
      {backdrop !== null && <Image image={backdrop} alt="" ratio="backdrop" sizes="100vw" className="item-backdrop" />}
      <div className="item-head">
        {poster !== null && (
          <div className="item-poster">
            <Image image={poster} alt={t('item.posterOf', { title: item.title })} ratio={poster.kind === 'thumb' ? 'thumb' : 'poster'} sizes="12rem" />
          </div>
        )}
        <div className="item-main">
          <h2>{item.title}</h2>
          {item.originalTitle !== null && item.originalTitle !== item.title && (
            <p className="item-original">{item.originalTitle}</p>
          )}
          <Facts item={item} />
          {actions}
          {item.summary !== null && item.summary !== '' && <p className="item-summary">{item.summary}</p>}
        </div>
      </div>
      {item.kind === 'show' && <SeasonTabs showId={item.id} />}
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
