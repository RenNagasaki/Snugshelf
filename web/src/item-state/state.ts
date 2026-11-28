import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { unwrap } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';
import { applyUserState, type ItemCard, type UserState } from '../ui/items';

/** Body von `PUT /items/{id}/state`: `null` = unverändert. */
export type StatePatch = components['schemas']['StatePatch'];

export const emptyPatch: StatePatch = { watched: null, favorite: null, rating: null, clearRating: null, watchlist: null };

/** Bewertung 0 bis 100 ↔ 5 Sterne in 20er-Schritten. */
export const maxStars = 5;

export function starsToRating(stars: number): number {
  return Math.min(maxStars, Math.max(0, Math.round(stars))) * 20;
}

export function ratingToStars(rating: UserState['rating']): number {
  return rating === null ? 0 : Math.round(Number(rating) / 20);
}

/** Serie und Staffel gelten als gesehen, wenn keine sichtbare Episode ungesehen ist. */
export function isContainer(kind: ItemCard['kind']): boolean {
  return kind === 'show' || kind === 'season';
}

export function isWatched(kind: ItemCard['kind'], state: UserState): boolean {
  return isContainer(kind) ? state.unwatchedCount !== null && Number(state.unwatchedCount) === 0 : state.watched;
}

/**
 * Vermutlicher Stand nach dem Patch, bis der Server antwortet. Bei Serie und Staffel kennt nur der Server die Zahl der
 * Episoden: gesehen setzt `unwatchedCount` auf 0, ungesehen lässt sie bis zur Antwort stehen.
 */
export function optimisticState(kind: ItemCard['kind'], state: UserState, patch: StatePatch): UserState {
  const next: UserState = { ...state };
  if (patch.watched !== null) {
    if (isContainer(kind)) {
      if (patch.watched) next.unwatchedCount = 0;
    } else if (patch.watched !== state.watched) {
      next.watched = patch.watched;
      next.playCount = Number(state.playCount) + (patch.watched ? 1 : -1);
      if (patch.watched) next.positionTicks = 0;
    }
  }
  if (patch.favorite !== null) next.favorite = patch.favorite;
  if (patch.watchlist != null) next.watchlist = patch.watchlist;
  if (patch.clearRating === true) next.rating = null;
  else if (patch.rating !== null) next.rating = patch.rating;
  return next;
}

/**
 * Ändert den eigenen Status eines Items: zeigt den vermuteten Stand sofort in allen geladenen Abfragen
 * (`applyUserState`), übernimmt die Antwort des Servers oder nimmt bei einem Fehler den alten Stand zurück. Andere Tabs
 * und Geräte ziehen über das Event `item-state` nach (`ui/items.ts`).
 */
export function useSetItemState(item: { readonly id: string; readonly kind: ItemCard['kind']; readonly userState: UserState }) {
  const { api } = useServices();
  const client = useQueryClient();
  const [error, setError] = useState<unknown>(null);
  const mutation = useMutation({
    mutationFn: async (patch: StatePatch) =>
      unwrap(await api.PUT('/api/v1/items/{id}/state', { params: { path: { id: item.id } }, body: patch })),
    onMutate: (patch: StatePatch) => {
      setError(null);
      const previous = item.userState;
      applyUserState(client, item.id, optimisticState(item.kind, previous, patch));
      return { previous };
    },
    onError: (e: unknown, _patch, context) => {
      if (context !== undefined) applyUserState(client, item.id, context.previous);
      setError(e);
    },
    onSuccess: (state: UserState) => {
      applyUserState(client, item.id, state);
    },
  });
  return {
    set: (patch: Partial<StatePatch>) => {
      mutation.mutate({ ...emptyPatch, ...patch });
    },
    pending: mutation.isPending,
    error,
  };
}
