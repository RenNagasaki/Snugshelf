import { Link, useNavigate } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import type { HlsLoader } from '../player/hls';
import { Player } from '../player/Player';
import { nextEntry, usePlaylist } from '../playlists/api';
import { ErrorText } from '../ui/forms';
import { useItemDetail } from '../ui/itemDetail';
import '../player/player.css';
import { Skeleton, TitleBones } from '../ui/Skeleton';

/**
 * Wiedergabe `/play/$id` (Bereich `player`): Überschrift „Playing …“ (bleibt, `browse.spec.ts` prüft sie), der Player aus
 * `player/Player.tsx` (decide, Direct Play oder hls.js, Ablauf D35, Spurwechsel, Progress) und der Rückweg. Mit
 * `?playlist=` (D123) springt er am Ende zum nächsten Eintrag und nennt ihn vorab.
 */
export function PlayerPage({ id, loadHls, playlist }: { readonly id: string; readonly loadHls?: HlsLoader; readonly playlist?: string }) {
  const { t } = useTranslation();
  const item = useItemDetail(id);
  const list = usePlaylist(playlist);
  const navigate = useNavigate();
  if (item.isPending)
    return (
      <Skeleton>
        <TitleBones />
        <div className="bone media-thumb" />
      </Skeleton>
    );
  if (item.isError) return <ErrorText error={item.error} />;
  const next = list.data === undefined ? null : nextEntry(list.data, id);
  const onEnded =
    next === null || playlist === undefined
      ? undefined
      : () => {
          void navigate({ to: '/play/$id', params: { id: next.item.id }, search: { playlist } });
        };
  return (
    <section className="player-page" aria-labelledby="player-title">
      <h2 id="player-title" className="page-title">{t('player.title', { title: item.data.title })}</h2>
      <Player item={item.data} {...(loadHls === undefined ? {} : { loadHls })} {...(onEnded === undefined ? {} : { onEnded })} />
      {next !== null && <p className="player-next">{t('playlists.nextUp', { title: next.item.title })}</p>}
      <Link to="/item/$id" params={{ id }}>
        {t('player.back')}
      </Link>
    </section>
  );
}
