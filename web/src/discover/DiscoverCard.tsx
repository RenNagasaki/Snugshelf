import { Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { Tag } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { PosterFallback } from '../ui/Image';
import { imageUrl } from '../ui/items';
import { AvailabilityBadges } from '../requests/AvailabilityBadges';
import { availabilityBadges } from '../requests/model';
import { CardRequestButton } from '../requests/RequestButton';
import { useToggleWatchlist, type DiscoverEntry } from './discover';
import './discover.css';

function Poster({ entry }: { readonly entry: DiscoverEntry }) {
  const { baseUrl } = useServices();
  return entry.posterUrl === null ? (
    <PosterFallback title={entry.title} className="discover-poster" />
  ) : (
    <img className="discover-poster" src={imageUrl(baseUrl, entry.posterUrl)} alt="" loading="lazy" />
  );
}

/**
 * Ein Titel aus Discover (D127): Poster, Titel, Jahr, Bewertung; im Regal mit Link aufs Item, sonst Poster und Titel
 * mit Link auf die Discover-Detailseite (D149); Merken als Knopf.
 */
export function DiscoverCard({ entry }: { readonly entry: DiscoverEntry }) {
  const { t } = useTranslation();
  const toggle = useToggleWatchlist();
  const label = t(entry.watchlist ? 'discover.remove' : 'discover.add', { title: entry.title });
  const meta = [entry.year === null ? null : String(entry.year), entry.rating === null ? null : `★ ${(Number(entry.rating) / 10).toFixed(1)}`]
    .filter((x) => x !== null)
    .join(' · ');
  return (
    <article className="discover-card">
      <div className="discover-media">
        {entry.itemId === null ? (
          <Link to="/discover/$kind/$catalogueId" params={{ kind: entry.kind, catalogueId: entry.catalogueId }} tabIndex={-1} aria-hidden="true">
            <Poster entry={entry} />
          </Link>
        ) : (
          <Link to="/item/$id" params={{ id: entry.itemId }} aria-label={t('discover.open', { title: entry.title })}>
            <Poster entry={entry} />
          </Link>
        )}
        <IconButton
          icon="bookmark"
          className="card-action discover-action"
          size={20}
          pressed={entry.watchlist}
          filled={entry.watchlist}
          label={label}
          tipAlign="end"
          disabled={toggle.isPending}
          onClick={() => {
            toggle.mutate({ entry, on: !entry.watchlist });
          }}
        />
      </div>
      <h3 className="discover-title">
        {entry.itemId === null ? (
          <Link to="/discover/$kind/$catalogueId" params={{ kind: entry.kind, catalogueId: entry.catalogueId }}>
            {entry.title}
          </Link>
        ) : (
          entry.title
        )}
      </h3>
      {meta !== '' && <p className="discover-meta">{meta}</p>}
      {availabilityBadges(entry.availability).length > 0 ? (
        <AvailabilityBadges availability={entry.availability} />
      ) : (
        entry.itemId !== null && <Tag tone="ok">{t('discover.onShelf')}</Tag>
      )}
      <CardRequestButton kind={entry.kind} catalogueId={entry.catalogueId} title={entry.title} availability={entry.availability} />
      {entry.overview !== null && <p className="discover-overview">{entry.overview}</p>}
      <ErrorText error={toggle.error} />
    </article>
  );
}
