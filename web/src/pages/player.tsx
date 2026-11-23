import { Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import type { HlsLoader } from '../player/hls';
import { Player } from '../player/Player';
import { ErrorText } from '../ui/forms';
import { useItemDetail } from '../ui/itemDetail';
import '../player/player.css';

/**
 * Wiedergabe `/play/$id` (Bereich `player`): Überschrift „Playing …“ (bleibt, `browse.spec.ts` prüft sie), der Player aus
 * `player/Player.tsx` (decide, Direct Play oder hls.js, Ablauf D35, Spurwechsel, Progress) und der Rückweg.
 */
export function PlayerPage({ id, loadHls }: { readonly id: string; readonly loadHls?: HlsLoader }) {
  const { t } = useTranslation();
  const item = useItemDetail(id);
  if (item.isPending) return <p>{t('app.loading')}</p>;
  if (item.isError) return <ErrorText error={item.error} />;
  return (
    <section className="player-page" aria-labelledby="player-title">
      <h2 id="player-title">{t('player.title', { title: item.data.title })}</h2>
      <Player item={item.data} {...(loadHls === undefined ? {} : { loadHls })} />
      <Link to="/item/$id" params={{ id }}>
        {t('player.back')}
      </Link>
    </section>
  );
}
