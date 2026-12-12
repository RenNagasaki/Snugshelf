import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { unwrap } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServerEvent, useServices } from '../app/context';
import { notificationEvent } from '../notifications/model';

export type ReviewList = components['schemas']['ItemReviewList'];
export type Review = components['schemas']['ItemReviewView'];
export type Recipient = components['schemas']['RecommendationRecipientView'];
export type SendResult = components['schemas']['RecommendationSendResult'];
export type Recommendation = components['schemas']['RecommendationView'];

/** What is recommended: a library item, or a Discover title by kind and TMDB id. */
export type RecommendTarget = { readonly itemId: string } | { readonly kind: 'movie' | 'show'; readonly tmdbId: string };

export const socialKeys = {
  reviews: (itemId: string) => ['reviews', itemId] as const,
  recipients: (target: RecommendTarget) => ['recommendations', 'recipients', target] as const,
  recommendations: ['recommendations', 'list'] as const,
  list: (libraryId: string | undefined) => ['recommendations', 'list', libraryId ?? 'all'] as const,
};

export function useReviews(itemId: string) {
  const { api } = useServices();
  return useQuery({
    queryKey: socialKeys.reviews(itemId),
    queryFn: async ({ signal }) => unwrap(await api.GET('/api/v1/items/{id}/reviews', { params: { path: { id: itemId } }, signal })),
  });
}

export function useReviewActions(itemId: string) {
  const { api } = useServices();
  const queries = useQueryClient();
  const refresh = () => queries.invalidateQueries({ queryKey: socialKeys.reviews(itemId) });
  const save = useMutation({
    mutationFn: async (text: string) => unwrap(await api.PUT('/api/v1/items/{id}/reviews/me', { params: { path: { id: itemId } }, body: { text } })),
    onSuccess: refresh,
  });
  const removeOwn = useMutation({
    mutationFn: async () => {
      unwrap(await api.DELETE('/api/v1/items/{id}/reviews/me', { params: { path: { id: itemId } } }));
    },
    onSettled: refresh,
  });
  const removeAny = useMutation({
    mutationFn: async (reviewId: string) => {
      unwrap(await api.DELETE('/api/v1/reviews/{id}', { params: { path: { id: reviewId } } }));
    },
    onSettled: refresh,
  });
  return { save, removeOwn, removeAny };
}

function targetQuery(target: RecommendTarget) {
  return 'itemId' in target ? { itemId: target.itemId } : { kind: target.kind, tmdbId: target.tmdbId };
}

export function useRecipients(target: RecommendTarget) {
  const { api } = useServices();
  return useQuery({
    queryKey: socialKeys.recipients(target),
    queryFn: async ({ signal }) => unwrap(await api.GET('/api/v1/recommendations/recipients', { params: { query: targetQuery(target) }, signal })),
  });
}

export function useSendRecommendation(target: RecommendTarget) {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async ({ userIds, note }: { readonly userIds: readonly string[]; readonly note: string }) =>
      unwrap(
        await api.POST('/api/v1/recommendations', {
          body: {
            itemId: 'itemId' in target ? target.itemId : null,
            kind: 'kind' in target ? target.kind : null,
            tmdbId: 'tmdbId' in target ? target.tmdbId : null,
            userIds: [...userIds],
            note: note.trim() === '' ? null : note,
          },
        }),
      ),
    onSettled: () => queries.invalidateQueries({ queryKey: socialKeys.recipients(target) }),
  });
}

/** Open recommendations to the signed-in user; a new one arrives with the event `notification` and reloads the list. */
export function useRecommendations(libraryId?: string) {
  const { api } = useServices();
  const queries = useQueryClient();
  const reload = useCallback(() => {
    void queries.invalidateQueries({ queryKey: socialKeys.recommendations });
  }, [queries]);
  useServerEvent(notificationEvent, reload);
  return useQuery({
    queryKey: socialKeys.list(libraryId),
    queryFn: async ({ signal }) =>
      unwrap(await api.GET('/api/v1/recommendations', { params: { query: libraryId === undefined ? {} : { libraryId } }, signal })),
  });
}

export function useDismissRecommendation() {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async (id: string) => {
      unwrap(await api.POST('/api/v1/recommendations/{id}/dismiss', { params: { path: { id } } }));
    },
    onSettled: () => queries.invalidateQueries({ queryKey: socialKeys.recommendations }),
  });
}
