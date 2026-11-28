import { useTranslation } from 'react-i18next';
import { useAuth } from '../app/context';
import type { CardSlotProps, ItemSlotProps } from '../item/slots';
import { ErrorText } from '../ui/forms';
import { isContainer, isWatched, maxStars, ratingToStars, starsToRating, useSetItemState } from './state';
import './item-state.css';

/**
 * Status-Knöpfe der Detailseite (Slot `actions`, Plan `m2-state`): Gesehen, Favorit, Merkliste (D122), Bewertung mit 5 Sternen. Bei Serie
 * und Staffel wirkt „Gesehen“ auf alle sichtbaren Episoden. Nur für Angemeldete.
 */
export function ItemStateActions({ item }: ItemSlotProps) {
  const { t } = useTranslation();
  const auth = useAuth();
  const state = useSetItemState(item);
  if (auth.status !== 'signedIn') return null;
  const watched = isWatched(item.kind, item.userState);
  const stars = ratingToStars(item.userState.rating);
  const container = isContainer(item.kind);
  return (
    <div className="item-state" role="group" aria-label={t('itemState.group')}>
      <button
        type="button"
        aria-pressed={watched}
        onClick={() => {
          state.set({ watched: !watched });
        }}
      >
        <span aria-hidden="true">{watched ? '✓ ' : ''}</span>
        {t(container ? 'itemState.watchedAll' : 'itemState.watched')}
      </button>
      <button
        type="button"
        aria-pressed={item.userState.favorite}
        onClick={() => {
          state.set({ favorite: !item.userState.favorite });
        }}
      >
        <span aria-hidden="true">{item.userState.favorite ? '★ ' : '☆ '}</span>
        {t('itemState.favorite')}
      </button>
      <button
        type="button"
        aria-pressed={item.userState.watchlist}
        onClick={() => {
          state.set({ watchlist: !item.userState.watchlist });
        }}
      >
        <span aria-hidden="true">{item.userState.watchlist ? '✓ ' : '+ '}</span>
        {t('itemState.watchlist')}
      </button>
      <fieldset className="item-rating">
        <legend>{t('itemState.rating')}</legend>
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
          <button
            type="button"
            className="link"
            onClick={() => {
              state.set({ clearRating: true });
            }}
          >
            {t('itemState.clearRating')}
          </button>
        )}
      </fieldset>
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
      <button
        type="button"
        className="card-action"
        aria-pressed={on}
        aria-label={label}
        title={label}
        onClick={() => {
          state.set({ watchlist: !on });
        }}
      >
        <span aria-hidden="true">{on ? '✓' : '+'}</span>
      </button>
      <ErrorText error={state.error} />
    </>
  );
}
