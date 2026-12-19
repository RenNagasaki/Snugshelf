import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { unwrap } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServerEvent, useServices } from '../app/context';
import { notificationKeys } from '../notifications/api';
import { notificationEvent } from '../notifications/model';

export type ReviewList = components['schemas']['ItemReviewList'];
export type Review = components['schemas']['ItemReviewView'];
export type Recipient = components['schemas']['RecommendationRecipientView'];
export type SendResult = components['schemas']['RecommendationSendResult'];
export type Recommendation = components['schemas']['RecommendationView'];
export type BlockedUser = components['schemas']['BlockedUserView'];

/** SSE type of a change of the own blocks (VIEWS.md 8.2). */
export const userBlocksEvent = 'user-blocks';

/** What is recommended: a library item, or a Discover title by kind and TMDB id. */
export type RecommendTarget = { readonly itemId: string } | { readonly kind: 'movie' | 'show'; readonly catalogueId: string };

export const socialKeys = {
  reviews: (itemId: string) => ['reviews', itemId] as const,
  recipients: (target: RecommendTarget) => ['recommendations', 'recipients', target] as const,
  recommendations: ['recommendations', 'list'] as const,
  list: (libraryId: string | undefined) => ['recommendations', 'list', libraryId ?? 'all'] as const,
  allReviews: ['reviews'] as const,
  blocks: ['users', 'me', 'blocks'] as const,
};

/** Everything a block hides or shows again: the block list, reviews, recommendations and the notification box. */
function useBlockRefresh() {
  const queries = useQueryClient();
  return useCallback(() => {
    for (const queryKey of [socialKeys.blocks, socialKeys.allReviews, socialKeys.recommendations, notificationKeys.all])
      void queries.invalidateQueries({ queryKey });
  }, [queries]);
}

/** A block or unblock on another device or tab reloads what it hides. */
export function useUserBlockEvents() {
  useServerEvent(userBlocksEvent, useBlockRefresh());
}

export function useReviews(itemId: string) {
  const { api } = useServices();
  useUserBlockEvents();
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
  return 'itemId' in target ? { itemId: target.itemId } : { kind: target.kind, catalogueId: target.catalogueId };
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
            catalogueId: 'catalogueId' in target ? target.catalogueId : null,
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
  useUserBlockEvents();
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

/** What a report names: a review or the note of a recommendation (VIEWS.md 8.2). */
export interface ReportTarget {
  readonly kind: 'review' | 'recommendation';
  readonly id: string;
}

/** Reports foreign content to the admins (one admin notice per entry, rate limited on the server). */
export function useReport() {
  const { api } = useServices();
  return useMutation({
    mutationFn: async (target: ReportTarget) => {
      const params = { params: { path: { id: target.id } } };
      if (target.kind === 'review') unwrap(await api.POST('/api/v1/reviews/{id}/report', params));
      else unwrap(await api.POST('/api/v1/recommendations/{id}/report', params));
    },
  });
}

/** The users the signed-in user blocked, by name; live through `user-blocks`. */
export function useBlockedUsers() {
  const { api } = useServices();
  useUserBlockEvents();
  return useQuery({
    queryKey: socialKeys.blocks,
    queryFn: async ({ signal }) => unwrap(await api.GET('/api/v1/users/me/blocks', { signal })),
  });
}

export function useBlockUser() {
  const { api } = useServices();
  const refresh = useBlockRefresh();
  return useMutation({
    mutationFn: async (userId: string) => {
      unwrap(await api.PUT('/api/v1/users/me/blocks/{userId}', { params: { path: { userId } } }));
    },
    onSettled: refresh,
  });
}

export function useUnblockUser() {
  const { api } = useServices();
  const refresh = useBlockRefresh();
  return useMutation({
    mutationFn: async (userId: string) => {
      unwrap(await api.DELETE('/api/v1/users/me/blocks/{userId}', { params: { path: { userId } } }));
    },
    onSettled: refresh,
  });
}
