import { queryOptions, useQuery, useQueryClient, type QueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useMemo, useSyncExternalStore } from 'react';
import { unwrap, type ApiClient } from '../api/client';
import { useServerEvent, useServices } from '../app/context';
import type { ServerEvent } from '../events/sse';
import type { HomeView } from '../ui/items';
import { browserStorage } from '../ui/storage';
import { continueWatchingKey, featuredKey, recentlyAddedKey } from './home';

/** Blocks of the home page without a hub of their own (D155): switched like the hub sections. */
export const recommendationsKey = 'recommendations';
export const surpriseKey = 'surprise';

/** Client event of the own home shelves (server `ClientEventTypes.HomeShelves`). */
export const homeShelvesEvent = 'home-shelves';

type Hub = HomeView['hubs'][number];

/**
 * Fächer der Startseite (D129) in der Standardreihenfolge, je Hub-Art oder Block eins. Reihenfolge und Schalter liegen
 * auf dem Server (`GET`/`PUT /users/me/home-shelves`); Hubs, die hier fehlen, stehen immer da.
 */
export const shelfKeys = [featuredKey, continueWatchingKey, recommendationsKey, recentlyAddedKey, surpriseKey, 'next-up', 'watchlist', 'soon-deleted'] as const;
export type ShelfKey = (typeof shelfKeys)[number];

export interface HomeShelf {
  readonly key: string;
  readonly on: boolean;
}

export interface HomeShelves {
  readonly stored: boolean;
  readonly shelves: readonly HomeShelf[];
}

export const defaultShelves: HomeShelves = { stored: false, shelves: shelfKeys.map((key) => ({ key, on: true })) };

const isShelfKey = (key: string): key is ShelfKey => (shelfKeys as readonly string[]).includes(key);

/** Off only when the list switches the key off; keys the list does not name are on. */
export function isShelfOn(shelves: readonly HomeShelf[], key: string): boolean {
  return shelves.find((s) => s.key === key)?.on !== false;
}

/** Nur die Hubs eingeschalteter Fächer. */
export function shelfHubs(hubs: readonly Hub[], shelves: readonly HomeShelf[]): Hub[] {
  return hubs.filter((h) => isShelfOn(shelves, h.key));
}

/** The hubs of one shelf, in the server's order. */
export function hubsOf<T extends Hub>(hubs: readonly T[], key: ShelfKey): T[] {
  return hubs.filter((h) => h.key === key);
}

/** Hubs without a shelf of this client (a newer server's): the home page shows them as rows after the shelves. */
export function unshelvedHubs<T extends Hub>(hubs: readonly T[]): T[] {
  return hubs.filter((h) => !isShelfKey(h.key));
}

/** The shelves this client knows, in the list's order, known keys the list lacks appended in default order and on. */
export function knownShelves(shelves: readonly HomeShelf[]): { readonly key: ShelfKey; readonly on: boolean }[] {
  const known = shelves.filter((s): s is { key: ShelfKey; on: boolean } => isShelfKey(s.key));
  const missing = shelfKeys.filter((key) => !known.some((s) => s.key === key)).map((key) => ({ key, on: true }));
  return [...known, ...missing];
}

/** 1-based place of `key` among the known shelves of `shelves`, 0 when it is not one. */
export function positionOf(shelves: readonly HomeShelf[], key: ShelfKey): number {
  return knownShelves(shelves).findIndex((s) => s.key === key) + 1;
}

/** Keys of the switched-on known shelves in the order the home page shows them. */
export function homeOrder(shelves: readonly HomeShelf[]): ShelfKey[] {
  return knownShelves(shelves)
    .filter((s) => s.on)
    .map((s) => s.key);
}

/** Every known shelf once, so a stored list never loses one; keys of other clients stay where they are. */
function complete(shelves: readonly HomeShelf[]): HomeShelf[] {
  return [...shelves, ...shelfKeys.filter((key) => !shelves.some((s) => s.key === key)).map((key) => ({ key, on: true }))];
}

export function switchShelf(shelves: readonly HomeShelf[], key: ShelfKey, on: boolean): HomeShelf[] {
  return complete(shelves).map((s) => (s.key === key ? { key, on } : s));
}

/**
 * `key` one place up (`-1`) or down (`1`) among the known shelves: it swaps with the next known neighbour, keys of
 * other clients keep their positions. At either end the list stays as it is.
 */
export function moveShelf(shelves: readonly HomeShelf[], key: ShelfKey, delta: -1 | 1): HomeShelf[] {
  const list = complete(shelves);
  const positions = list.flatMap((s, i) => (isShelfKey(s.key) ? [i] : []));
  const at = positions.findIndex((i) => list[i]?.key === key);
  const to = positions[at + delta];
  const from = positions[at];
  if (at < 0 || to === undefined || from === undefined) return list;
  const next = [...list];
  [next[from], next[to]] = [list[to] as HomeShelf, list[from] as HomeShelf];
  return next;
}

/** A list from server data; `null` for anything else. */
export function parseShelves(value: unknown): HomeShelf[] | null {
  if (!Array.isArray(value)) return null;
  const shelves = value.filter((s): s is HomeShelf => typeof s === 'object' && s !== null && typeof (s as HomeShelf).key === 'string' && typeof (s as HomeShelf).on === 'boolean');
  return shelves.length === value.length ? shelves.map(({ key, on }) => ({ key, on })) : null;
}

// Before the server stored them, shelves lived in the browser (key -> bool); read once to move them to the server.
const legacyPrefix = 'snugshelf-shelves-';

/** The switches this browser kept for `userId` before the server stored them, `null` without any. */
export function readLegacyShelves(userId: string, storage: Pick<Storage, 'getItem'> | null = browserStorage()): Partial<Record<ShelfKey, boolean>> | null {
  try {
    const raw = storage?.getItem(legacyPrefix + userId) ?? null;
    if (raw === null) return null;
    const value: unknown = JSON.parse(raw);
    if (typeof value !== 'object' || value === null || Array.isArray(value)) return {};
    return Object.fromEntries(Object.entries(value).filter(([key, on]) => isShelfKey(key) && typeof on === 'boolean'));
  } catch {
    return {};
  }
}

export function dropLegacyShelves(userId: string, storage: Pick<Storage, 'removeItem'> | null = browserStorage()): void {
  try {
    storage?.removeItem(legacyPrefix + userId);
  } catch {
    // Storage gone: the next load tries again and the server then says the list is stored.
  }
}

/** The legacy switches as a full list in default order. */
export function legacyList(choice: Partial<Record<ShelfKey, boolean>>): HomeShelf[] {
  return shelfKeys.map((key) => ({ key, on: choice[key] !== false }));
}

export const homeShelvesKey = ['users', 'me', 'home-shelves'] as const;

export function homeShelvesQuery(api: ApiClient) {
  return queryOptions({
    queryKey: homeShelvesKey,
    queryFn: async (): Promise<HomeShelves> => {
      const view = unwrap(await api.GET('/api/v1/users/me/home-shelves'));
      return { stored: view.stored, shelves: parseShelves(view.shelves) ?? defaultShelves.shelves };
    },
    // Events of other tabs only reach a mounted page: refetch on every mount instead.
    staleTime: 0,
  });
}

/**
 * Sends the own home shelves: one `PUT` in flight, the latest list after it. Lives per `QueryClient`, so leaving
 * `/sections` does not drop a save. While busy, `local` is the list to show; the query takes only the answer to the
 * last request. `onStored` runs after a list reached the server (the legacy import drops its local key then).
 */
export class ShelvesSaver {
  private readonly listeners = new Set<() => void>();
  private wanted: { readonly shelves: readonly HomeShelf[]; readonly onStored?: (() => void) | undefined } | null = null;
  private inFlight = false;
  private snapshot: { readonly local: readonly HomeShelf[] | null; readonly error: unknown } = { local: null, error: null };
  readonly imported = new Set<string>();

  constructor(
    private readonly client: QueryClient,
    private readonly api: ApiClient,
  ) {}

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  getSnapshot = () => this.snapshot;

  get busy(): boolean {
    return this.snapshot.local !== null;
  }

  set(shelves: readonly HomeShelf[], onStored?: () => void): void {
    this.wanted = { shelves, onStored };
    this.update({ local: shelves, error: null });
    this.next();
  }

  private next(): void {
    if (this.inFlight || this.wanted === null) return;
    const wanted = this.wanted;
    this.wanted = null;
    this.inFlight = true;
    void this.send(wanted.shelves, wanted.onStored);
  }

  private async send(shelves: readonly HomeShelf[], onStored: (() => void) | undefined): Promise<void> {
    let stored: HomeShelf[] | null = null;
    let error: unknown = null;
    try {
      const view = unwrap(await this.api.PUT('/api/v1/users/me/home-shelves', { body: { shelves: shelves.map(({ key, on }) => ({ key, on })) } }));
      stored = parseShelves(view.shelves);
    } catch (e) {
      error = e;
    }
    this.inFlight = false;
    if (stored !== null) onStored?.();
    if (this.wanted !== null) {
      this.next();
      return;
    }
    if (stored !== null) {
      this.client.setQueryData<HomeShelves>(homeShelvesKey, { stored: true, shelves: stored });
      this.update({ local: null, error: null });
    } else {
      this.update({ local: null, error });
      void this.client.invalidateQueries({ queryKey: homeShelvesKey });
    }
  }

  private update(snapshot: ShelvesSaver['snapshot']): void {
    this.snapshot = snapshot;
    for (const listener of this.listeners) listener();
  }
}

const savers = new WeakMap<QueryClient, ShelvesSaver>();

export function shelvesSaverFor(client: QueryClient, api: ApiClient): ShelvesSaver {
  let saver = savers.get(client);
  if (saver === undefined) {
    saver = new ShelvesSaver(client, api);
    savers.set(client, saver);
  }
  return saver;
}

/**
 * Home shelves of the signed-in user: the list to show (`undefined` while loading, the default after an error),
 * `save` and the last save error. On the first load per user a choice this browser kept before the server stored
 * shelves moves to the server once (only while nothing is stored there), then its local key goes; `home-shelves` events
 * of other tabs and devices replace the list unless an own save is in flight.
 */
export function useHomeShelves(userId: string | undefined) {
  const { api } = useServices();
  const client = useQueryClient();
  const query = useQuery({ ...homeShelvesQuery(api), enabled: userId !== undefined });
  const saver = useMemo(() => shelvesSaverFor(client, api), [client, api]);
  const state = useSyncExternalStore(saver.subscribe, saver.getSnapshot);
  const data = query.data;
  useEffect(() => {
    if (userId === undefined || data === undefined || saver.imported.has(userId)) return;
    saver.imported.add(userId);
    const legacy = readLegacyShelves(userId);
    if (legacy === null) return;
    if (data.stored || Object.keys(legacy).length === 0) {
      dropLegacyShelves(userId);
      return;
    }
    saver.set(legacyList(legacy), () => {
      dropLegacyShelves(userId);
    });
  }, [userId, data, saver]);
  const onEvent = useCallback(
    (event: ServerEvent) => {
      if (saver.busy) return;
      let shelves: HomeShelf[] | null;
      try {
        shelves = parseShelves((JSON.parse(event.data) as { shelves?: unknown }).shelves);
      } catch {
        return;
      }
      if (shelves !== null) client.setQueryData<HomeShelves>(homeShelvesKey, { stored: true, shelves });
    },
    [client, saver],
  );
  useServerEvent(homeShelvesEvent, onEvent);
  const save = useCallback(
    (shelves: readonly HomeShelf[]) => {
      saver.set(shelves);
    },
    [saver],
  );
  const shelves = state.local ?? data?.shelves ?? (query.isError ? defaultShelves.shelves : undefined);
  return { shelves, save, error: state.error ?? (query.isError ? query.error : null) };
}
