import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { unwrap } from '../api/client';
import { useServerEvent, useServices } from '../app/context';
import type { ServerEvent } from '../events/sse';
import { notificationEvent, notificationPrefsEvent, type NotificationPrefs } from './model';

export const notificationKeys = {
  all: ['notifications'] as const,
  list: () => ['notifications', 'list'] as const,
  prefs: () => ['notification-prefs'] as const,
};

export const pageSize = 30;

/** The own box, newest first, page by page; `unread` comes with every page, the first page's value is current. */
export function useNotifications() {
  const { api } = useServices();
  return useInfiniteQuery({
    queryKey: notificationKeys.list(),
    queryFn: async ({ pageParam, signal }) =>
      unwrap(
        await api.GET('/api/v1/notifications', {
          params: { query: { limit: pageSize, ...(pageParam === null ? {} : { before: pageParam }) } },
          signal,
        }),
      ),
    initialPageParam: null as string | null,
    getNextPageParam: (last) => last.nextBefore,
  });
}

/** Any change of the own box, from this or another device, reloads list and count. */
export function useNotificationEvents() {
  const queries = useQueryClient();
  const handler = useCallback(() => {
    void queries.invalidateQueries({ queryKey: notificationKeys.all });
  }, [queries]);
  useServerEvent(notificationEvent, handler);
}

export function useNotificationActions() {
  const { api } = useServices();
  const queries = useQueryClient();
  const refresh = () => queries.invalidateQueries({ queryKey: notificationKeys.all });
  const markRead = useMutation({
    mutationFn: async (ids: readonly string[]) => {
      for (const id of ids) unwrap(await api.POST('/api/v1/notifications/{id}/read', { params: { path: { id } } }));
    },
    onSettled: refresh,
  });
  const markAllRead = useMutation({
    mutationFn: async () => {
      unwrap(await api.POST('/api/v1/notifications/read-all'));
    },
    onSettled: refresh,
  });
  const remove = useMutation({
    mutationFn: async (ids: readonly string[]) => {
      for (const id of ids) unwrap(await api.DELETE('/api/v1/notifications/{id}', { params: { path: { id } } }));
    },
    onSettled: refresh,
  });
  return { markRead, markAllRead, remove };
}

export function useNotificationPrefs() {
  const { api } = useServices();
  const queries = useQueryClient();
  const handler = useCallback(
    (event: ServerEvent) => {
      const { off } = JSON.parse(event.data) as { off?: unknown };
      if (!Array.isArray(off)) return;
      queries.setQueryData<NotificationPrefs>(notificationKeys.prefs(), (old) =>
        old === undefined ? old : { ...old, off: off.filter((k): k is string => typeof k === 'string') },
      );
    },
    [queries],
  );
  useServerEvent(notificationPrefsEvent, handler);
  return useQuery({
    queryKey: notificationKeys.prefs(),
    queryFn: async () => unwrap(await api.GET('/api/v1/users/me/notification-prefs')),
  });
}

export function useSaveNotificationPrefs() {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async (off: readonly string[]) => unwrap(await api.PUT('/api/v1/users/me/notification-prefs', { body: { off: [...off] } })),
    onMutate: (off) => {
      queries.setQueryData<NotificationPrefs>(notificationKeys.prefs(), (old) => (old === undefined ? old : { ...old, off: [...off] }));
    },
    onSuccess: (saved) => {
      queries.setQueryData(notificationKeys.prefs(), saved);
    },
    onError: () => queries.invalidateQueries({ queryKey: notificationKeys.prefs() }),
  });
}
