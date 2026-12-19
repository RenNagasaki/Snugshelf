import { useTranslation } from 'react-i18next';
import { ErrorText } from '../ui/forms';
import { useWishes } from './discover';
import { DiscoverCard } from './DiscoverCard';

/** Auf der Merkliste: gemerkte Titel aus Discover, die noch in keiner sichtbaren Bibliothek stehen (D127). */
export function WatchlistWishes() {
  const { t } = useTranslation();
  const wishes = useWishes();
  if (wishes.isError) return <ErrorText error={wishes.error} />;
  if (wishes.data === undefined || wishes.data.length === 0) return null;
  return (
    <section className="discover-wishes" aria-labelledby="wishes-title">
      <h3 id="wishes-title">{t('discover.wishes')}</h3>
      <ul className="discover-grid" aria-labelledby="wishes-title">
        {wishes.data.map((entry) => (
          <li key={`${entry.kind}-${entry.catalogueId}`}>
            <DiscoverCard entry={entry} />
          </li>
        ))}
      </ul>
    </section>
  );
}
