import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { unwrap } from '../api/client';
import { useServerEvent, useServices } from '../app/context';
import type { RequestCreate, RequestDecision, RequestKind, RequestStatus, RequestView } from './model';
import { requestChangedEvent } from './model';

export type RequestScope = 'mine' | 'all';

export const requestKeys = {
  all: ['requests'] as const,
  list: (scope: RequestScope, status: RequestStatus | null, page: number) => ['requests', 'list', scope, status, page] as const,
  pending: () => ['requests', 'pending'] as const,
};

/** The title detail lives under `discover`, so a request change also refreshes the cards. */
export const titleKey = (kind: RequestKind, tmdbId: string) => ['discover', 'title', kind, tmdbId] as const;

/** Live *arr values; kept outside `requests` so a `request-changed` event does not ask the instances again. */
export const optionsKey = (kind: RequestKind, is4K: boolean) => ['request-options', kind, is4K] as const;

export function useRequestList(scope: RequestScope, status: RequestStatus | null, page: number) {
  const { api } = useServices();
  return useQuery({
    queryKey: requestKeys.list(scope, status, page),
    queryFn: async () =>
      unwrap(await api.GET('/api/v1/requests', { params: { query: { scope, page, ...(status === null ? {} : { status }) } } })),
    placeholderData: keepPreviousData,
  });
}

/** Pending requests for the admin nav badge (`total` of the first page). */
export function usePendingCount(enabled: boolean) {
  const { api } = useServices();
  return useQuery({
    queryKey: requestKeys.pending(),
    queryFn: async () => Number(unwrap(await api.GET('/api/v1/requests', { params: { query: { scope: 'all', status: 'pending', page: 1 } } })).total),
    enabled,
  });
}

export function useDiscoverTitle(kind: RequestKind, tmdbId: string) {
  const { api } = useServices();
  return useQuery({
    queryKey: titleKey(kind, tmdbId),
    queryFn: async () => unwrap(await api.GET('/api/v1/discover/{kind}/{tmdbId}', { params: { path: { kind, tmdbId } } })),
    staleTime: 0,
  });
}

export function useRequestOptions(kind: RequestKind, is4K: boolean, enabled: boolean) {
  const { api } = useServices();
  return useQuery({
    queryKey: optionsKey(kind, is4K),
    queryFn: async () => unwrap(await api.GET('/api/v1/requests/options', { params: { query: { kind, is4K } } })),
    enabled,
    staleTime: 0,
  });
}

async function refreshAfterChange(queries: ReturnType<typeof useQueryClient>) {
  await Promise.all([
    queries.invalidateQueries({ queryKey: requestKeys.all }),
    queries.invalidateQueries({ queryKey: ['discover'] }),
  ]);
}

export function useCreateRequest() {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async (body: RequestCreate) => unwrap(await api.POST('/api/v1/requests', { body })),
    onSuccess: () => refreshAfterChange(queries),
  });
}

export type RequestCommand =
  | { readonly action: 'approve'; readonly request: RequestView; readonly body: RequestDecision }
  | { readonly action: 'decline'; readonly request: RequestView; readonly reason: string }
  | { readonly action: 'retry'; readonly request: RequestView }
  | { readonly action: 'cancel'; readonly request: RequestView };

/** Approve, decline, retry and cancel; every list and the cards reload afterwards, also after an error (stale version). */
export function useRequestCommand() {
  const { api } = useServices();
  const queries = useQueryClient();
  return useMutation({
    mutationFn: async (command: RequestCommand) => {
      const path = { params: { path: { id: command.request.id } } };
      switch (command.action) {
        case 'approve':
          return unwrap(await api.POST('/api/v1/requests/{id}/approve', { ...path, body: command.body }));
        case 'decline': {
          const reason = command.reason.trim();
          return unwrap(await api.POST('/api/v1/requests/{id}/decline', { ...path, body: { version: command.request.version, reason: reason === '' ? null : reason } }));
        }
        case 'retry':
          return unwrap(await api.POST('/api/v1/requests/{id}/retry', path));
        case 'cancel': {
          const result = await api.DELETE('/api/v1/requests/{id}', path);
          if (!result.response.ok) unwrap(result);
          return null;
        }
      }
    },
    onSettled: () => refreshAfterChange(queries),
  });
}

/** `request-changed` (owner and admins): lists, the pending count and the availability of cards and titles reload. */
export function useRequestEvents() {
  const queries = useQueryClient();
  const handler = useCallback(() => {
    void refreshAfterChange(queries);
  }, [queries]);
  useServerEvent(requestChangedEvent, handler);
}
