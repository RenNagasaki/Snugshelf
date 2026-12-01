import { useTranslation } from 'react-i18next';
import { useAuth } from '../app/context';
import type { CardSlotProps, ItemSlotProps } from '../item/slots';
import { Icon, iconPaths } from '../ui/icons';
import { PlayButton } from './PlayButton';
import './player.css';

export { isPlayable } from './PlayButton';

/**
 * Knopf „Abspielen“ der Detailseite (Slot `actions` order 5): Film und Episode direkt, Serie und Staffel über das Ziel
 * des Servers (erste ungesehene Folge, D122). Nur angemeldet.
 */
export function PlayAction({ item }: ItemSlotProps) {
  const { t } = useTranslation();
  const auth = useAuth();
  if (auth.status !== 'signedIn') return null;
  return (
    <PlayButton id={item.id} kind={item.kind} className="play-action">
      <span aria-hidden="true">▶ </span>
      {t('player.play')}
    </PlayButton>
  );
}

/** Kleiner Abspielen-Knopf auf einer `PosterCard` (Slot `cardActions` order 5, D121). */
export function CardPlayAction({ card }: CardSlotProps) {
  const { t } = useTranslation();
  const auth = useAuth();
  if (auth.status !== 'signedIn') return null;
  const label = t('player.playTitle', { title: card.title });
  return (
    <PlayButton id={card.id} kind={card.kind} className="card-action" label={label}>
      <Icon d={iconPaths.play} size={18} filled />
    </PlayButton>
  );
}
