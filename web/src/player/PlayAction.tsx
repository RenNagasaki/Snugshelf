import { Link } from '@tanstack/react-router';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../app/context';
import type { ItemSlotProps } from '../item/slots';
import type { ItemDetail } from '../ui/items';
import './player.css';

/** Abspielbar sind Filme und Episoden, Serie und Staffel bekommen „Weiterschauen“ erst mit `m3-progress`. */
export function isPlayable(kind: ItemDetail['kind']): boolean {
  return kind === 'movie' || kind === 'episode';
}

/**
 * Knopf „Abspielen“ der Detailseite (Slot `actions` order 5, ROADMAP M3 0c): Link auf `/play/$id`. Stub bis
 * `m3-player-web`, das hier Fortsetzen ab `userState.positionTicks` ergänzt.
 */
export function PlayAction({ item }: ItemSlotProps) {
  const { t } = useTranslation();
  const auth = useAuth();
  if (auth.status !== 'signedIn' || !isPlayable(item.kind)) return null;
  return (
    <Link to="/play/$id" params={{ id: item.id }} className="play-action">
      <span aria-hidden="true">▶ </span>
      {t('player.play')}
    </Link>
  );
}
