import type { Query, QueryClient } from '@tanstack/react-query';
import { useMemo } from 'react';
import type { components } from '../api/schema.gen';
import type { ServerEvent } from '../events/sse';
import { useHiddenLibraryIds } from './libraries';

/**
 * Items in der WebUI (ROADMAP M2 „0c WebUI“): DTO-Typen, Query-Schlüssel und die Pflege des Caches aus den Events
 * `item`, `item-merged`, `item-state`, `library-changed` und `progress` (M3, Plan `m3-progress`). Jede Abfrage, die Items liefert, nimmt ihren Schlüssel
 * aus `itemKeys`, sonst treffen die Events sie nicht.
 */
export type ItemCard = components['schemas']['ItemCard'];
export type ItemDetail = components['schemas']['ItemView'];
export type ItemCardPage = components['schemas']['ItemCardPage'];
export type ItemImage = components['schemas']['ItemImageView'];
export type UserState = components['schemas']['UserStateView'];
export type HomeView = components['schemas']['HomeView'];
export type SearchResult = components['schemas']['SearchResult'];

/** Event-Typen aus ClientEventTypes (Server, `Core/Events/ItemEvents.cs`). */
export const ItemEventTypes = {
  item: 'item',
  itemMerged: 'item-merged',
  itemState: 'item-state',
  libraryChanged: 'library-changed',
  /** Lösch-Kandidat an einem Item (M4, `CleanupCandidateClientEvent`): `deleteAt` der Karten, Hinweis der Detailseite, Hub „Bald gelöscht“. */
  cleanupCandidate: 'cleanup-candidate',
} as const;

/** Event-Typ des Fortschritts einer eigenen Session (Server `ClientEventTypes.Progress`, `Core/Events/PlaybackEvents.cs`). */
export const ProgressEventType = 'progress';

/**
 * Query-Schlüssel. Alle beginnen mit `items`. Listen und Facetten tragen die Bibliothek an Stelle 2 (`all` ohne), damit
 * `library-changed` sie ohne Blick in die Daten trifft. Filter und Sortierung gehören als ein Objekt ans Ende.
 */
export const itemKeys = {
  all: ['items'] as const,
  list: (libraryId: string | null, query: object = {}) => ['items', 'list', libraryId ?? 'all', query] as const,
  facets: (libraryId: string | null, query: object = {}) => ['items', 'facets', libraryId ?? 'all', query] as const,
  detail: (id: string) => ['items', 'detail', id] as const,
  children: (id: string) => ['items', 'children', id] as const,
  home: () => ['items', 'home'] as const,
  search: (q: string) => ['items', 'search', q] as const,
};

type Card = { readonly id: string; readonly userState: UserState };

function isCard(value: unknown): value is Card {
  return typeof value === 'object' && value !== null && typeof (value as { id?: unknown }).id === 'string' && 'userState' in value;
}

/**
 * Bildet jede Karte (und das Item einer Detailabfrage) in den bekannten Formen ab: Karte/Detail, Liste von Karten,
 * `{ items }` (Seite, Suche), `{ hubs: [{ items }] }` (Home), `{ pages }` (unendliche Abfragen). Unverändertes bleibt
 * dasselbe Objekt, damit React Query nichts neu rendert.
 */
export function mapCards(data: unknown, fn: (card: Card) => Card): unknown {
  if (Array.isArray(data)) {
    const mapped = data.map((x: unknown) => mapCards(x, fn));
    return mapped.some((x, i) => x !== data[i]) ? mapped : data;
  }
  if (typeof data !== 'object' || data === null) return data;
  if (isCard(data)) return fn(data);
  let changed = false;
  const copy: Record<string, unknown> = { ...data };
  for (const key of ['items', 'hubs', 'pages'] as const) {
    if (key in copy) {
      const next = mapCards(copy[key], fn);
      if (next !== copy[key]) {
        copy[key] = next;
        changed = true;
      }
    }
  }
  return changed ? copy : data;
}

/** true, wenn eine der Karten (oder das Detail) eine der IDs hat. */
export function containsItem(data: unknown, ids: ReadonlySet<string>): boolean {
  let found = false;
  mapCards(data, (card) => {
    if (ids.has(card.id)) found = true;
    return card;
  });
  return found;
}

function belongsTo(value: unknown, hidden: ReadonlySet<string>): boolean {
  if (typeof value !== 'object' || value === null) return false;
  const { libraryId, item } = value as { libraryId?: unknown; item?: unknown };
  return (typeof libraryId === 'string' && hidden.has(libraryId)) || (item !== value && belongsTo(item, hidden));
}

/**
 * The card filter of every item list (work package m8-ext decision 7): drops from every array of `data` the entries of
 * a hidden library, cards and what carries one in `item` (playlist entries, recommendations) or names the library
 * (hubs, collections). Containers stay, so infinite query pages keep their count; unchanged parts stay the same objects.
 */
export function withoutLibraries<T>(data: T, hidden: ReadonlySet<string>): T {
  if (hidden.size === 0) return data;
  return drop(data, hidden) as T;
}

function drop(data: unknown, hidden: ReadonlySet<string>): unknown {
  if (Array.isArray(data)) {
    const kept = data.filter((x: unknown) => !belongsTo(x, hidden));
    const mapped = kept.map((x: unknown) => drop(x, hidden));
    return mapped.length === data.length && mapped.every((x, i) => x === data[i]) ? data : mapped;
  }
  if (typeof data !== 'object' || data === null) return data;
  let changed = false;
  const copy: Record<string, unknown> = { ...data };
  for (const [key, value] of Object.entries(copy)) {
    const next = drop(value, hidden);
    if (next !== value) {
      copy[key] = next;
      changed = true;
    }
  }
  return changed ? copy : data;
}

/** `data` without the entries of libraries this WebUI does not draw (`withoutLibraries`), the same object while unchanged. */
export function useDrawableItems<T>(data: T): T {
  const hidden = useHiddenLibraryIds();
  return useMemo(() => withoutLibraries(data, hidden), [data, hidden]);
}

/** Setzt den eigenen Status eines Items in alle geladenen Abfragen (nach `PUT /items/{id}/state`). */
export function applyUserState(client: QueryClient, itemId: string, state: UserState): void {
  client.setQueriesData({ queryKey: itemKeys.all }, (data: unknown) =>
    data === undefined ? data : mapCards(data, (card) => (card.id === itemId ? { ...card, userState: state } : card)),
  );
}

/**
 * Event `progress` (M-2): setzt `positionTicks`/`watched` in jede Karte des Items (ohne Netz). Home wird nur verworfen,
 * wenn sich die Zugehörigkeit zu „Weiterschauen“ oder „Nächste Folge“ ändert: eine Karte wechselt zwischen
 * `positionTicks == 0` und `> 0`, oder `watched` ändert sich. Zähler wie `unwatchedCount` kommen über `item-state`.
 */
export function applyProgress(client: QueryClient, itemId: string, positionTicks: number, watched: boolean): void {
  // Ein Objekt statt `let`: die Zuweisung im Callback sieht die Typprüfung sonst nicht.
  const membership = { changed: false };
  client.setQueriesData({ queryKey: itemKeys.all }, (data: unknown) =>
    data === undefined
      ? data
      : mapCards(data, (card) => {
          if (card.id !== itemId) return card;
          const before = card.userState;
          const hadPosition = Number(before.positionTicks) > 0;
          if (Number(before.positionTicks) === positionTicks && before.watched === watched) return card;
          if (hadPosition !== positionTicks > 0 || before.watched !== watched) membership.changed = true;
          return { ...card, userState: { ...before, positionTicks, watched } };
        }),
  );
  if (membership.changed) void client.invalidateQueries({ queryKey: itemKeys.home() });
}

const keyPart = (query: Query, index: number) => query.queryKey[index];

/** Liste oder Facetten der Bibliothek (`null` = jede) oder über alle Bibliotheken. */
const isLibraryList = (query: Query, libraryId: string | null) => {
  const kind = keyPart(query, 1);
  const library = keyPart(query, 2);
  return (kind === 'list' || kind === 'facets') && (libraryId === null || library === libraryId || library === 'all');
};

/** Abfrage enthält eines der Items (Karte oder Detail). */
const hasItem = (query: Query, ids: ReadonlySet<string>) =>
  containsItem(query.state.data, ids) || (keyPart(query, 1) === 'detail' && ids.has(String(keyPart(query, 2))));

/** Listen, Facetten, Home und Suche der Bibliothek (`null` = alle), dazu jede Abfrage mit einem der Items. */
function invalidateFor(client: QueryClient, libraryId: string | null, ids: ReadonlySet<string>): Promise<void> {
  return client.invalidateQueries({
    queryKey: itemKeys.all,
    predicate: (query) => {
      const kind = keyPart(query, 1);
      if (kind === 'list' || kind === 'facets') return isLibraryList(query, libraryId);
      // Neue Kinder kennt keine geladene Liste, Home und Suche mischen Bibliotheken: neu laden, nur aktive laden sofort.
      if (kind === 'children' || kind === 'home' || kind === 'search') return true;
      return hasItem(query, ids);
    },
  });
}

function parse(data: string): Record<string, unknown> | null {
  try {
    const value: unknown = JSON.parse(data);
    return typeof value === 'object' && value !== null ? (value as Record<string, unknown>) : null;
  } catch {
    return null;
  }
}

const str = (value: unknown) => (typeof value === 'string' ? value : null);

/** Pflegt den Cache aus einem Server-Event. Andere Typen und unlesbare Daten ignoriert sie. */
export function applyItemEvent(client: QueryClient, event: ServerEvent): void {
  const data = parse(event.data);
  if (data === null) return;
  switch (event.type) {
    case ItemEventTypes.item: {
      const id = str(data.itemId);
      if (id !== null) void invalidateFor(client, str(data.libraryId), new Set([id]));
      break;
    }
    case ItemEventTypes.itemMerged: {
      const from = str(data.fromItemId);
      const into = str(data.itemId);
      if (from === null || into === null) break;
      // Die Detailseite des alten Items leitet selbst um (`useItemMerged`), ihre Daten gibt es nicht mehr.
      client.removeQueries({ queryKey: itemKeys.detail(from), exact: true });
      void invalidateFor(client, str(data.libraryId), new Set([from, into]));
      break;
    }
    case ItemEventTypes.itemState: {
      const ids = Array.isArray(data.itemIds) ? new Set(data.itemIds.filter((x): x is string => typeof x === 'string')) : new Set<string>();
      if (ids.size > 0)
        void client.invalidateQueries({
          queryKey: itemKeys.all,
          predicate: (query) => hasItem(query, ids),
        });
      // Merkliste, Weiterschauen und Nächste Folge können ein Item aufnehmen, das die Startseite noch nicht zeigt (D122).
      if (ids.size > 0) void client.invalidateQueries({ queryKey: itemKeys.home() });
      break;
    }
    case ItemEventTypes.cleanupCandidate: {
      const id = str(data.itemId);
      if (id === null) break;
      const ids = new Set([id]);
      void client.invalidateQueries({
        queryKey: itemKeys.all,
        predicate: (query) => keyPart(query, 1) === 'home' || hasItem(query, ids),
      });
      break;
    }
    case ProgressEventType: {
      const id = str(data.itemId);
      const position = data.positionTicks;
      if (id !== null && typeof position === 'number' && typeof data.watched === 'boolean') applyProgress(client, id, position, data.watched);
      break;
    }
    case ItemEventTypes.libraryChanged: {
      const libraryId = str(data.libraryId);
      void client.invalidateQueries({
        queryKey: itemKeys.all,
        predicate: (query) => {
          const kind = keyPart(query, 1);
          if (kind === 'list' || kind === 'facets') return isLibraryList(query, libraryId);
          if (kind === 'detail') return (query.state.data as { libraryId?: unknown } | undefined)?.libraryId === libraryId;
          return true;
        },
      });
      break;
    }
  }
}

/** Hängt die Cache-Pflege an den Event-Hub (einmal, in `main.tsx`). Rückgabe meldet ab. */
export function bindItemEvents(events: { subscribe(listener: (event: ServerEvent) => void): () => void }, client: QueryClient): () => void {
  return events.subscribe((event) => {
    applyItemEvent(client, event);
  });
}

/** Bild-URL aus dem DTO (relativ, ohne führenden Schrägstrich) mit `Http:BaseUrl` und optionaler Breite. */
export function imageUrl(baseUrl: string, url: string, width?: number): string {
  const full = `${baseUrl}/${url.replace(/^\//, '')}`;
  return width === undefined ? full : `${full}${full.includes('?') ? '&' : '?'}w=${String(width)}`;
}

/** Feste Breiten des Servers (ARCHITECTURE §5), andere rundet er auf. */
export const imageWidths = [160, 320, 640, 1280, 1920] as const;
