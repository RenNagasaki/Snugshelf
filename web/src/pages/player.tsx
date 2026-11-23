import { Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { ErrorText } from '../ui/forms';
import { useItemDetail } from '../ui/itemDetail';
import '../player/player.css';

/**
 * Wiedergabe `/play/$id` (Bereich `player`, ROADMAP M3 0c): in Welle 0 nur Titel und Rückweg. Den Player mit hls.js,
 * `decide`, Retry (D35) und den Progress über `player/progress.ts` baut `m3-player-web` hier ein.
 */
export function PlayerPage({ id }: { readonly id: string }) {
  const { t } = useTranslation();
  const item = useItemDetail(id);
  if (item.isPending) return <p>{t('app.loading')}</p>;
  if (item.isError) return <ErrorText error={item.error} />;
  return (
    <section className="player-page" aria-labelledby="player-title">
      <h2 id="player-title">{t('player.title', { title: item.data.title })}</h2>
      <p role="status">{t('player.pending')}</p>
      <Link to="/item/$id" params={{ id }}>
        {t('player.back')}
      </Link>
    </section>
  );
}
