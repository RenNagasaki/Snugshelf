import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../api/problem';
import { useServices } from '../app/context';
import { BackLink } from '../detail/BackLink';
import { DetailLayout, type DetailFact } from '../detail/DetailLayout';
import { tmdbRatingFact } from '../detail/facts';
import { formatRuntime } from '../item/detail/format';
import { AvailabilityBadges } from '../requests/AvailabilityBadges';
import { useRequestEvents } from '../requests/api';
import { PageHeader } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import { IconButton, IconLink } from '../ui/IconButton';
import { PosterFallback } from '../ui/Image';
import { imageUrl } from '../ui/items';
import { DetailBones, Skeleton, TitleBones } from '../ui/Skeleton';
import { catalogueProviderLabel, useDiscoverLists } from './catalogueLists';
import { discoverDetailsQuery, entryOfDetails, isDiscoverKind, useToggleWatchlist, type DiscoverDetails, type DiscoverKind } from './discover';
import { DiscoverSeasons } from './DiscoverSeasons';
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
 * `/discover/$kind/$catalogueId` (D149, D155 (11)): a catalogue title on the shared detail layout, with request status, watchlist
 * toggle, the item slots (request button), trailers, gallery, cast and crew and, for shows, the seasons. An unknown kind
 * is the 404 state, without a call.
 */
export function DiscoverDetailPage({ kind, catalogueId }: { readonly kind: string; readonly catalogueId: string }) {
  return isDiscoverKind(kind) ? <LoadedDetail kind={kind} catalogueId={catalogueId} /> : <DetailError notFound error={null} />;
}

function LoadedDetail({ kind, catalogueId }: { readonly kind: DiscoverKind; readonly catalogueId: string }) {
  const { api } = useServices();
  const details = useQuery(discoverDetailsQuery(api, kind, catalogueId));
  const lists = useDiscoverLists();
  useRequestEvents();
  if (details.isPending) return <DiscoverDetailSkeleton />;
  if (details.isError) return <DetailError notFound={details.error instanceof ApiError && details.error.problem.status === 404} error={details.error} />;
  return <DetailView details={details.data} provider={catalogueProviderLabel(lists.data, details.data.catalogueId)} />;
}

/** Error states keep a page heading (404: the title, otherwise "cannot be loaded") and lead back. */
function DetailError({ notFound, error }: { readonly notFound: boolean; readonly error: unknown }) {
  const { t } = useTranslation();
  return (
    <section className="discover-detail-error">
      <PageHeader title={t(notFound ? 'discover.detail.notFound' : 'discover.detail.unavailable')} />
      {error === null ? <p className="error">{t('errors.discover.not_found')}</p> : <ErrorText error={error} />}
      <BackLink fallback={{ to: '/discover' }} />
    </section>
  );
}

function DetailView({ details, provider }: { readonly details: DiscoverDetails; readonly provider: string | undefined }) {
  const { t, i18n } = useTranslation();
  const { baseUrl } = useServices();
  const toggle = useToggleWatchlist();

  const facts: DetailFact[] = [];
  if (details.year !== null) facts.push({ label: t('item.year'), value: String(details.year) });
  const runtime = details.runtimeMinutes === null ? null : formatRuntime(t, Number(details.runtimeMinutes) * 60);
  if (runtime !== null) facts.push({ label: t('item.runtime'), value: runtime });
  const age = details.contentRating ?? (details.ageRating === null ? null : t('discover.detail.ageValue', { age: Number(details.ageRating) }));
  if (age !== null && age !== '') facts.push({ label: t('item.contentRating'), value: age });
  const rating = tmdbRatingFact(t, i18n.language, details.rating, details.voteCount);
  if (rating !== null) facts.push(rating);
  if (details.genres.length > 0) facts.push({ label: t('item.genres'), value: details.genres.join(', ') });

  return (
    <DetailLayout
      variant="discover"
      slotProps={{
        title: {
          kind: details.kind,
          catalogueId: details.catalogueId,
          itemId: details.itemId ?? undefined,
          name: details.title,
          availability: details.availability,
        },
      }}
      nav={<BackLink fallback={{ to: '/discover' }} />}
      backdrop={details.backdropUrl ?? details.posterUrl}
      poster={
        <div className="item-poster">
          {details.posterUrl === null ? (
            <PosterFallback title={details.title} className="discover-detail-poster" />
          ) : (
            <img className="discover-detail-poster" src={imageUrl(baseUrl, details.posterUrl)} alt={t('item.posterOf', { title: details.title })} />
          )}
        </div>
      }
      eyebrow={t(`item.kinds.${details.kind}`)}
      title={details.title}
      originalTitle={details.originalTitle}
      facts={facts}
      tagline={details.tagline}
      summary={details.overview}
      status={<AvailabilityBadges availability={details.availability} />}
      actions={
        <>
          <IconButton
            icon="bookmark"
            pressed={details.watchlist}
            filled={details.watchlist}
            label={t('discover.detail.watchlist')}
            disabled={toggle.isPending}
            onClick={() => {
              toggle.mutate({ entry: entryOfDetails(details), on: !details.watchlist });
            }}
          />
          {details.itemId !== null && (
            <IconLink to="/item/$id" params={{ id: details.itemId }} icon="details" label={t('discover.detail.onShelf')} />
          )}
        </>
      }
      afterActions={<ErrorText error={toggle.error} />}
      trailers={details.trailers}
      trailerThumb={details.gallery.find((g) => g.kind === 'backdrop')?.thumbUrl ?? details.backdropUrl}
      gallery={details.gallery}
      cast={details.cast}
      crew={details.crew}
      seasons={details.kind === 'show' ? <DiscoverSeasons catalogueId={details.catalogueId} /> : null}
      footer={
        provider !== undefined && (
          <p className="discover-source">
            {t(details.trailers.length > 0 ? 'discover.detail.sourceOfWithTrailers' : 'discover.detail.sourceOf', { provider })}
          </p>
        )
      }
    />
  );
}
