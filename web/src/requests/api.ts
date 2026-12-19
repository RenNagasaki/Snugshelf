import { keepPreviousData, queryOptions, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback, useRef, useState } from 'react';
import { unwrap, type ApiClient } from '../api/client';
import { useServerEvent, useServices } from '../app/context';
import {
  outcomeOfCreated,
  outcomeOfError,
  outcomeOfLocal,
  quickDraft,
  requestChangedEvent,
  toRequestCreate,
  validateRequestDraft,
  type Quality,
  type QuickOutcome,
  type RequestCreate,
  type RequestDecision,
  type RequestKind,
  type RequestStatus,
  type RequestView,
} from './model';

export type RequestScope = 'mine' | 'all';

export const requestKeys = {
  all: ['requests'] as const,
  list: (scope: RequestScope, status: RequestStatus | null, page: number) => ['requests', 'list', scope, status, page] as const,
  pending: () => ['requests', 'pending'] as const,
};

/** The title detail lives under `discover`, so a request change also refreshes the cards. */
export const titleKey = (kind: RequestKind, catalogueId: string) => ['discover', 'title', kind, catalogueId] as const;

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

export function titleQuery(api: ApiClient, kind: RequestKind, catalogueId: string) {
  return queryOptions({
    queryKey: titleKey(kind, catalogueId),
    queryFn: async () => unwrap(await api.GET('/api/v1/discover/{kind}/{catalogueId}', { params: { path: { kind, catalogueId } } })),
    staleTime: 0,
  });
}

export function useDiscoverTitle(kind: RequestKind, catalogueId: string, enabled = true) {
  const { api } = useServices();
  return useQuery({ ...titleQuery(api, kind, catalogueId), enabled });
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
    onSettled: () => refreshAfterChange(queries),
  });
}

/** A title detail loaded for the menu within this window is reused by the quick request; an invalidated one is read again. */
const quickDetailFreshMs = 30_000;

/**
 * Send state of one request button: a quick request (title detail, local check, POST with the default request target)
 * or the dialog's body. One send at a time; the last outcome stays until the next send.
 */
export function useSendRequest(kind: RequestKind, catalogueId: string) {
  const { api } = useServices();
  const queries = useQueryClient();
  const { mutateAsync } = useCreateRequest();
  const busy = useRef(false);
  const [sending, setSending] = useState(false);
  const [outcome, setOutcome] = useState<QuickOutcome | null>(null);

  const run = useCallback(async (quality: Quality, body: () => Promise<RequestCreate | QuickOutcome>) => {
    if (busy.current) return;
    busy.current = true;
    setSending(true);
    try {
      const next = await body();
      if ('state' in next) {
        setOutcome(next);
        return;
      }
      setOutcome(outcomeOfCreated(await mutateAsync(next), quality));
    } catch (error) {
      setOutcome(outcomeOfError(error, quality));
    } finally {
      busy.current = false;
      setSending(false);
    }
  }, [mutateAsync]);

  const quick = useCallback(
    (quality: Quality) =>
      run(quality, async () => {
        const view = await queries.query({ ...titleQuery(api, kind, catalogueId), staleTime: quickDetailFreshMs });
        const draft = quickDraft(view, quality);
        return outcomeOfLocal(validateRequestDraft(draft, view), quality) ?? toRequestCreate(draft, undefined);
      }),
    [run, queries, api, kind, catalogueId],
  );

  const submit = useCallback((body: RequestCreate, quality: Quality) => run(quality, () => Promise.resolve(body)), [run]);

  return { quick, submit, outcome, sending };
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
