import { Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { useServices } from '../app/context';
import { ErrorText } from '../ui/forms';
import { imageUrl } from '../ui/items';
import { useToggleWatchlist, type DiscoverEntry } from './discover';
import './discover.css';

function Poster({ entry }: { readonly entry: DiscoverEntry }) {
  const { baseUrl } = useServices();
  return entry.posterUrl === null ? (
    <div className="discover-poster media-empty" aria-hidden="true">
      <span>{entry.title.slice(0, 1)}</span>
    </div>
  ) : (
    <img className="discover-poster" src={imageUrl(baseUrl, entry.posterUrl)} alt="" loading="lazy" />
  );
}

/** Ein Titel aus Discover (D127): Poster, Titel, Jahr, Bewertung; im Regal mit Link aufs Item; Merken als Knopf. */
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
          <Poster entry={entry} />
        ) : (
          <Link to="/item/$id" params={{ id: entry.itemId }} aria-label={t('discover.open', { title: entry.title })}>
            <Poster entry={entry} />
          </Link>
        )}
        {entry.itemId !== null && <span className="discover-badge">{t('discover.onShelf')}</span>}
        <button
          type="button"
          className="card-action discover-action"
          aria-pressed={entry.watchlist}
          aria-label={label}
          title={label}
          disabled={toggle.isPending}
          onClick={() => {
            toggle.mutate({ entry, on: !entry.watchlist });
          }}
        >
          <span aria-hidden="true">{entry.watchlist ? '✓' : '+'}</span>
        </button>
      </div>
      <h3 className="discover-title">{entry.title}</h3>
      {meta !== '' && <p className="discover-meta">{meta}</p>}
      {entry.overview !== null && <p className="discover-overview">{entry.overview}</p>}
      <ErrorText error={toggle.error} />
    </article>
  );
}
