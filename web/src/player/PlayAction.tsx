import type { ItemDetail } from '../ui/items';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../app/context';
import type { CardSlotProps, ItemSlotProps } from '../item/slots';
import { PlayButton } from './PlayButton';
import './player.css';

export { isPlayable } from './PlayButton';

/**
 * Knopf „Abspielen“ der Detailseite (Slot `actions` order 5): Film und Episode direkt, Serie und Staffel über das Ziel
 * des Servers (erste ungesehene Folge, D122). Nur angemeldet.
 */
export function PlayAction({ item }: ItemSlotProps) {
  return item === undefined ? null : <PlayActionFor item={item} />;
}

function PlayActionFor({ item }: { readonly item: ItemDetail }) {
  const { t } = useTranslation();
  const auth = useAuth();
  if (auth.status !== 'signedIn') return null;
  return (
    <PlayButton id={item.id} kind={item.kind} icon="play" className="play-action" label={t('player.play')} filled />
  );
}

/** Kleiner Abspielen-Knopf auf einer `PosterCard` (Slot `cardActions` order 5, D121). */
export function CardPlayAction({ card }: CardSlotProps) {
  const { t } = useTranslation();
  const auth = useAuth();
  if (auth.status !== 'signedIn') return null;
  const label = t('player.playTitle', { title: card.title });
  return (
    <PlayButton id={card.id} kind={card.kind} icon="play" className="card-action" label={label} size={18} filled tipAlign="start" />
  );
}
