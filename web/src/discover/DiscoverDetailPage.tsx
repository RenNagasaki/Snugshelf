import { useQuery } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../api/problem';
import { useServices } from '../app/context';
import { formatRuntime } from '../item/detail/format';
import { AvailabilityBadges } from '../requests/AvailabilityBadges';
import { useRequestEvents } from '../requests/api';
import { CardRequestButton } from '../requests/RequestButton';
import { PageHeader, ToggleButton } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import { Icon, iconLabel, iconPaths } from '../ui/icons';
import { PosterFallback } from '../ui/Image';
import { imageUrl } from '../ui/items';
import { PageBackdrop } from '../ui/PageBackdrop';
import { PersonCard } from '../ui/PersonCard';
import { DetailBones, Skeleton, TitleBones } from '../ui/Skeleton';
import { discoverDetailsQuery, entryOfDetails, isDiscoverKind, useToggleWatchlist, type DiscoverDetails, type DiscoverKind } from './discover';
import { Gallery } from './Gallery';
import { Trailers } from './Trailers';
import '../item/detail/detail.css';
import './discover.css';

/** Skeleton of the detail page (D128 stage 3), also while the sign-in is checked. */
export function DiscoverDetailSkeleton() {
  return (
    <Skeleton>
      <TitleBones size="line" />
      <DetailBones />
    </Skeleton>
  );
}

/**
 * `/discover/$kind/$tmdbId` (D149): a TMDB title in the look of the item page, with request button, watchlist toggle,
 * trailers, gallery, cast and crew. An unknown kind is the 404 state, without a call.
 */
export function DiscoverDetailPage({ kind, tmdbId }: { readonly kind: string; readonly tmdbId: string }) {
  return isDiscoverKind(kind) ? <LoadedDetail kind={kind} tmdbId={tmdbId} /> : <DetailError notFound error={null} />;
}

function LoadedDetail({ kind, tmdbId }: { readonly kind: DiscoverKind; readonly tmdbId: string }) {
  const { api } = useServices();
  const details = useQuery(discoverDetailsQuery(api, kind, tmdbId));
  useRequestEvents();
  if (details.isPending) return <DiscoverDetailSkeleton />;
  if (details.isError) return <DetailError notFound={details.error instanceof ApiError && details.error.problem.status === 404} error={details.error} />;
  return <DetailView details={details.data} />;
}

/** Error states keep a page heading (404: the title, otherwise "cannot be loaded") and lead back to Browse. */
function DetailError({ notFound, error }: { readonly notFound: boolean; readonly error: unknown }) {
  const { t } = useTranslation();
  return (
    <section className="discover-detail-error">
      <PageHeader title={t(notFound ? 'discover.detail.notFound' : 'discover.detail.unavailable')} />
      {error === null ? <p className="error">{t('errors.discover.not_found')}</p> : <ErrorText error={error} />}
      <Link to="/discover" className="back-link">
        {t('discover.title')}
      </Link>
    </section>
  );
}

function DetailView({ details }: { readonly details: DiscoverDetails }) {
  const { t } = useTranslation();
  const { baseUrl } = useServices();
  const toggle = useToggleWatchlist();
  const thumb = details.gallery.find((g) => g.kind === 'backdrop')?.thumbUrl ?? details.backdropUrl;
  return (
    <article className="item-page discover-detail">
      <Link to="/discover" className="back-link">
        {t('discover.title')}
      </Link>
      <PageBackdrop image={details.backdropUrl ?? details.posterUrl} />
      <div className="item-head">
        <div className="item-poster">
          {details.posterUrl === null ? (
            <PosterFallback title={details.title} className="discover-detail-poster" />
          ) : (
            <img className="discover-detail-poster" src={imageUrl(baseUrl, details.posterUrl)} alt={t('item.posterOf', { title: details.title })} />
          )}
        </div>
        <div className="item-main">
          <p className="eyebrow">{t(`item.kinds.${details.kind}`)}</p>
          <h2>{details.title}</h2>
          {details.originalTitle !== null && details.originalTitle !== details.title && <p className="item-original">{details.originalTitle}</p>}
          <Facts details={details} />
          {details.tagline !== null && details.tagline !== '' && <p className="discover-tagline">{details.tagline}</p>}
          {details.overview !== null && details.overview !== '' && <p className="item-summary">{details.overview}</p>}
          <AvailabilityBadges availability={details.availability} />
          <div className="actions">
            <CardRequestButton kind={details.kind} tmdbId={details.tmdbId} title={details.title} availability={details.availability} variant="detail" />
            <ToggleButton
              pressed={details.watchlist}
              className="icon-button"
              {...iconLabel(t('discover.detail.watchlist'))}
              disabled={toggle.isPending}
              onPressedChange={(on) => {
                toggle.mutate({ entry: entryOfDetails(details), on });
              }}
            >
              <Icon d={iconPaths.bookmark} filled={details.watchlist} />
            </ToggleButton>
            {details.itemId !== null && (
              <Link to="/item/$id" params={{ id: details.itemId }} className="button">
                {t('discover.detail.onShelf')}
              </Link>
            )}
          </div>
          <ErrorText error={toggle.error} />
        </div>
      </div>
      <Trailers trailers={details.trailers} thumbUrl={thumb} />
      <Gallery images={details.gallery} title={details.title} />
      <Credits details={details} />
      <p className="discover-source">{t('discover.detail.source')}</p>
    </article>
  );
}

function Facts({ details }: { readonly details: DiscoverDetails }) {
  const { t, i18n } = useTranslation();
  const facts: [string, ReactNode][] = [];
  if (details.year !== null) facts.push([t('item.year'), String(details.year)]);
  const runtime = details.runtimeMinutes === null ? null : formatRuntime(t, Number(details.runtimeMinutes) * 60);
  if (runtime !== null) facts.push([t('item.runtime'), runtime]);
  const age = details.contentRating ?? (details.ageRating === null ? null : t('discover.detail.ageValue', { age: Number(details.ageRating) }));
  if (age !== null && age !== '') facts.push([t('item.contentRating'), age]);
  if (details.rating !== null) {
    const value = new Intl.NumberFormat(i18n.language, { minimumFractionDigits: 1, maximumFractionDigits: 1 }).format(Number(details.rating) / 10);
    const votes = Number(details.voteCount);
    facts.push([t('discover.detail.tmdbRating'), t('discover.detail.ratingValue', { value, count: votes, votes: new Intl.NumberFormat(i18n.language).format(votes) })]);
  }
  if (details.genres.length > 0) facts.push([t('item.genres'), details.genres.join(', ')]);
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

/** Cast as a photo row in TMDB order, below it the crew; every person has a local page (`/person/$id`). */
function Credits({ details }: { readonly details: DiscoverDetails }) {
  const { t } = useTranslation();
  if (details.cast.length === 0 && details.crew.length === 0) return null;
  return (
    <section className="credits" aria-labelledby="discover-credits">
      <h3 id="discover-credits">{t('item.credits')}</h3>
      {details.cast.length > 0 && (
        <ul className="person-row" aria-label={t('item.cast')}>
          {details.cast.map((c, i) => (
            <li key={`${c.personId}-${String(i)}`}>
              <PersonCard id={c.personId} name={c.name} photoUrl={c.photoUrl} detail={c.role} />
            </li>
          ))}
        </ul>
      )}
      {details.crew.length > 0 && (
        <ul className="crew" aria-label={t('item.crew')}>
          {details.crew.map((c, i) => (
            <li key={`${c.personId}-${String(i)}`}>
              <Link to="/person/$id" params={{ id: c.personId }}>
                {c.name}
              </Link>{' '}
              ({c.role ?? t(`item.creditKinds.${c.kind}`)})
            </li>
          ))}
        </ul>
      )}
    </section>
  );
}
