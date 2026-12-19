import type { ItemDetail } from '../ui/items';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../app/context';
import type { CardSlotProps, ItemSlotProps } from '../item/slots';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { isContainer, isWatched, maxStars, ratingToStars, starsToRating, useSetItemState } from './state';
import './item-state.css';

/**
 * Status-Knöpfe der Detailseite (Slot `actions`, Plan `m2-state`): Gesehen, Favorit, Merkliste (D122), Bewertung mit 5 Sternen. Bei Serie
 * und Staffel wirkt „Gesehen“ auf alle sichtbaren Episoden. Nur für Angemeldete.
 */
export function ItemStateActions({ item }: ItemSlotProps) {
  return item === undefined ? null : <ItemStateActionsFor item={item} />;
}

function ItemStateActionsFor({ item }: { readonly item: ItemDetail }) {
  const { t } = useTranslation();
  const auth = useAuth();
  const state = useSetItemState(item);
  if (auth.status !== 'signedIn') return null;
  const watched = isWatched(item.kind, item.userState);
  const stars = ratingToStars(item.userState.rating);
  const container = isContainer(item.kind);
  return (
    <div className="item-state" role="group" aria-label={t('itemState.group')}>
      <IconButton
        icon="check"
        pressed={watched}
        label={t(container ? 'itemState.watchedAll' : 'itemState.watched')}
        onClick={() => {
          state.set({ watched: !watched });
        }}
      />
      <IconButton
        icon="heart"
        pressed={item.userState.favorite}
        filled={item.userState.favorite}
        label={t('itemState.favorite')}
        onClick={() => {
          state.set({ favorite: !item.userState.favorite });
        }}
      />
      <IconButton
        icon="bookmark"
        pressed={item.userState.watchlist}
        filled={item.userState.watchlist}
        label={t('itemState.watchlist')}
        onClick={() => {
          state.set({ watchlist: !item.userState.watchlist });
        }}
      />
      <div className="item-rating" role="group" aria-label={t('itemState.rating')}>
        {Array.from({ length: maxStars }, (_, i) => i + 1).map((n) => (
          <button
            key={n}
            type="button"
            className="star"
            aria-pressed={n === stars && item.userState.rating !== null}
            aria-label={t('itemState.stars', { count: n })}
            onClick={() => {
              state.set({ rating: starsToRating(n) });
            }}
          >
            <span aria-hidden="true">{n <= stars ? '★' : '☆'}</span>
          </button>
        ))}
        {item.userState.rating !== null && (
          <IconButton
            icon="cross"
            label={t('itemState.clearRating')}
            onClick={() => {
              state.set({ clearRating: true });
            }}
          />
        )}
      </div>
      <ErrorText error={state.error} />
    </div>
  );
}

/** Merkliste auf einer `PosterCard` (Slot `cardActions` order 10, D122). */
export function CardWatchlistAction({ card }: CardSlotProps) {
  const { t } = useTranslation();
  const auth = useAuth();
  const state = useSetItemState(card);
  if (auth.status !== 'signedIn') return null;
  const on = card.userState.watchlist;
  const label = t(on ? 'itemState.watchlistRemove' : 'itemState.watchlistAdd', { title: card.title });
  return (
    <>
      <IconButton
        icon="bookmark"
        className="card-action"
        size={20}
        pressed={on}
        filled={on}
        label={label}
        onClick={() => {
          state.set({ watchlist: !on });
        }}
      />
      <ErrorText error={state.error} />
    </>
  );
}
