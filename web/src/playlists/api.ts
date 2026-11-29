import { queryOptions, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { unwrap, type ApiClient } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';

export type PlaylistSummary = components['schemas']['PlaylistSummary'];
export type PlaylistView = components['schemas']['PlaylistView'];
export type PlaylistEntry = components['schemas']['PlaylistEntryView'];

/** Query-Schlüssel der Playlists (D123), alle unter `playlists`. */
export const playlistKeys = {
  all: ['playlists'] as const,
  list: () => ['playlists', 'list'] as const,
  detail: (id: string) => ['playlists', 'detail', id] as const,
};

export function usePlaylists(enabled = true) {
  const { api } = useServices();
  return useQuery({
    queryKey: playlistKeys.list(),
    enabled,
    queryFn: async () => unwrap(await api.GET('/api/v1/playlists')),
  });
}

export function playlistQuery(api: ApiClient, id: string) {
  return queryOptions({
    queryKey: playlistKeys.detail(id),
    queryFn: async () => unwrap(await api.GET('/api/v1/playlists/{id}', { params: { path: { id } } })),
  });
}

export function usePlaylist(id: string | undefined) {
  const { api } = useServices();
  return useQuery({ ...playlistQuery(api, id ?? ''), enabled: id !== undefined });
}

/**
 * Nächster Eintrag nach dem gerade gespielten Item, `null` am Ende oder wenn das Item nicht (mehr) in der Playlist steht.
 * Steht ein Item mehrfach darin, zählt das erste Vorkommen.
 */
export function nextEntry(playlist: Pick<PlaylistView, 'entries'>, itemId: string): PlaylistEntry | null {
  const index = playlist.entries.findIndex((e) => e.item.id === itemId);
  return index < 0 ? null : (playlist.entries[index + 1] ?? null);
}

/** Verschiebt einen Eintrag um `delta` Plätze und liefert die neue Reihenfolge der IDs; am Rand unverändert. */
export function moveEntry(entryIds: readonly string[], entryId: string, delta: number): string[] {
  const ids = [...entryIds];
  const from = ids.indexOf(entryId);
  const to = from + delta;
  if (from < 0 || to < 0 || to >= ids.length) return ids;
  ids.splice(from, 1);
  ids.splice(to, 0, entryId);
  return ids;
}

/** Schreibende Aufrufe; jede Antwort mit Playlist ersetzt deren Eintrag im Cache, die Liste lädt neu. */
export function usePlaylistActions() {
  const { api } = useServices();
  const client = useQueryClient();
  const store = (view: PlaylistView) => {
    client.setQueryData(playlistKeys.detail(view.id), view);
    void client.invalidateQueries({ queryKey: playlistKeys.list() });
    return view;
  };
  return {
    create: useMutation({
      mutationFn: async (input: { name: string; itemIds: string[] }) =>
        store(unwrap(await api.POST('/api/v1/playlists', { body: { name: input.name, itemIds: input.itemIds } }))),
    }),
    add: useMutation({
      mutationFn: async (input: { id: string; itemIds: string[] }) =>
        store(unwrap(await api.POST('/api/v1/playlists/{id}/items', { params: { path: { id: input.id } }, body: { itemIds: input.itemIds } }))),
    }),
    rename: useMutation({
      mutationFn: async (input: { id: string; name: string; version: number | string }) =>
        store(unwrap(await api.PUT('/api/v1/playlists/{id}', { params: { path: { id: input.id } }, body: { name: input.name, version: input.version } }))),
    }),
    reorder: useMutation({
      mutationFn: async (input: { id: string; entryIds: string[] }) =>
        store(unwrap(await api.PUT('/api/v1/playlists/{id}/order', { params: { path: { id: input.id } }, body: { entryIds: input.entryIds } }))),
    }),
    remove: useMutation({
      mutationFn: async (input: { id: string; entryId: string }) => {
        unwrap(await api.DELETE('/api/v1/playlists/{id}/items/{entryId}', { params: { path: { id: input.id, entryId: input.entryId } } }));
        await client.invalidateQueries({ queryKey: playlistKeys.all });
      },
    }),
    destroy: useMutation({
      mutationFn: async (id: string) => {
        unwrap(await api.DELETE('/api/v1/playlists/{id}', { params: { path: { id } } }));
        client.removeQueries({ queryKey: playlistKeys.detail(id) });
        await client.invalidateQueries({ queryKey: playlistKeys.list() });
      },
    }),
  };
}
