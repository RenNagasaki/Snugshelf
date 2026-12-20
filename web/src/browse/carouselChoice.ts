import { useQueryClient, type QueryClient } from '@tanstack/react-query';
import { useCallback, useMemo, useSyncExternalStore } from 'react';
import { unwrap, type ApiClient } from '../api/client';
import type { components } from '../api/schema.gen';
import { useServices } from '../app/context';
import type { ServerEvent } from '../events/sse';
import { itemKeys } from '../ui/items';
import { isBrowsableLibrary, useLibraries, useLibraryTypes, type LibraryTypes, type LibraryView } from '../ui/libraries';
import { useMe } from '../ui/me';
import type { CarouselMode } from './home';

type Me = components['schemas']['UserView'];

/** Client event of the own carousel choice (server `ClientEventTypes.HomeCarousel`, D152). */
export const homeCarouselEvent = 'home-carousel';

export const carouselModes = ['newest', 'random'] as const satisfies readonly CarouselMode[];

export interface CarouselChoice {
  readonly mode: CarouselMode;
  readonly libraryIds: readonly string[];
}

export const defaultCarouselChoice: CarouselChoice = { mode: 'newest', libraryIds: [] };

/** A choice from server data; `null` for anything else. An unknown mode counts as newest, like the hub label. */
export function parseCarouselChoice(value: unknown): CarouselChoice | null {
  if (typeof value !== 'object' || value === null) return null;
  const { mode, libraryIds } = value as { mode?: unknown; libraryIds?: unknown };
  if (typeof mode !== 'string' || !Array.isArray(libraryIds) || !libraryIds.every((id) => typeof id === 'string')) return null;
  return { mode: mode === 'random' ? 'random' : 'newest', libraryIds };
}

/** The stored choice of `/users/me`; a server or cache entry without `homeCarousel` means the default. */
export function choiceOf(me: Pick<Me, 'homeCarousel'> | undefined): CarouselChoice {
  return parseCarouselChoice(me?.homeCarousel) ?? defaultCarouselChoice;
}

function sameChoice(a: CarouselChoice, b: CarouselChoice): boolean {
  return a.mode === b.mode && a.libraryIds.length === b.libraryIds.length && a.libraryIds.every((id, i) => id === b.libraryIds[i]);
}

/** The libraries the random mode can draw from: the server's selectable set (visible, not deleting, browsable types). */
export function shelfLibraries(libraries: readonly LibraryView[], types: LibraryTypes | undefined): LibraryView[] {
  return libraries.filter((l) => l.deletingAt === null && isBrowsableLibrary(l, types));
}

/** `choice` with library `id` ticked or not, limited to `selectable` so a vanished library is not sent again. */
export function toggleLibrary(choice: CarouselChoice, id: string, on: boolean, selectable: readonly string[]): CarouselChoice {
  const ids = choice.libraryIds.filter((x) => x !== id && selectable.includes(x));
  return { ...choice, libraryIds: on ? [...ids, id] : ids };
}

function writeMe(client: QueryClient, choice: CarouselChoice): void {
  client.setQueryData<Me>(['users', 'me'], (me) => (me === undefined ? me : { ...me, homeCarousel: { mode: choice.mode, libraryIds: [...choice.libraryIds] } }));
}

/**
 * Sends the own carousel choice: one `PUT` in flight, the latest choice after it. Lives per `QueryClient`, so leaving
 * `/sections` does not drop a save. While busy, `local` is the choice to show; `/users/me` takes only the answer to the
 * last request, then the home hubs are refetched.
 */
export class CarouselChoiceSaver {
  private readonly listeners = new Set<() => void>();
  private wanted: CarouselChoice | null = null;
  private inFlight = false;
  private snapshot: { readonly local: CarouselChoice | null; readonly error: unknown } = { local: null, error: null };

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

  set(choice: CarouselChoice): void {
    this.wanted = choice;
    this.update({ local: choice, error: null });
    this.next();
  }

  private next(): void {
    if (this.inFlight || this.wanted === null) return;
    const choice = this.wanted;
    this.wanted = null;
    this.inFlight = true;
    void this.send(choice);
  }

  private async send(choice: CarouselChoice): Promise<void> {
    let stored: CarouselChoice | null = null;
    let error: unknown = null;
    try {
      const body = { mode: choice.mode, libraryIds: [...choice.libraryIds] };
      stored = parseCarouselChoice(unwrap(await this.api.PUT('/api/v1/users/me/home-carousel', { body })));
    } catch (e) {
      error = e;
    }
    this.inFlight = false;
    if (this.wanted !== null) {
      this.next();
      return;
    }
    if (stored !== null) {
      writeMe(this.client, stored);
      this.update({ local: null, error: null });
      void this.client.invalidateQueries({ queryKey: itemKeys.home() });
    } else {
      // The server keeps its last choice; a library may have gone or a stale page sent an old id.
      this.update({ local: null, error });
      void this.client.invalidateQueries({ queryKey: ['users', 'me'] });
      void this.client.invalidateQueries({ queryKey: ['libraries'] });
    }
  }

  private update(snapshot: CarouselChoiceSaver['snapshot']): void {
    this.snapshot = snapshot;
    for (const listener of this.listeners) listener();
  }
}

const savers = new WeakMap<QueryClient, CarouselChoiceSaver>();

export function carouselSaverFor(client: QueryClient, api: ApiClient): CarouselChoiceSaver {
  let saver = savers.get(client);
  if (saver === undefined) {
    saver = new CarouselChoiceSaver(client, api);
    savers.set(client, saver);
  }
  return saver;
}

/** `home-carousel` events of other tabs and devices into `/users/me` and the home hubs, unless an own save is in flight. */
export function bindHomeCarouselEvents(events: { subscribe(listener: (event: ServerEvent) => void): () => void }, client: QueryClient): () => void {
  return events.subscribe((event) => {
    if (event.type !== homeCarouselEvent) return;
    const me = client.getQueryData<Me>(['users', 'me']);
    if (me === undefined || savers.get(client)?.busy === true) return;
    let choice: CarouselChoice | null;
    try {
      choice = parseCarouselChoice(JSON.parse(event.data));
    } catch {
      return;
    }
    if (choice === null || sameChoice(choice, choiceOf(me))) return;
    writeMe(client, choice);
    void client.invalidateQueries({ queryKey: itemKeys.home() });
  });
}

/** Carousel choice of the signed-in user for `/sections`: the choice to show, the selectable libraries and `save`. */
export function useHomeCarouselChoice() {
  const { api } = useServices();
  const me = useMe();
  const libraries = useLibraries();
  const types = useLibraryTypes();
  const client = useQueryClient();
  const saver = useMemo(() => carouselSaverFor(client, api), [client, api]);
  const state = useSyncExternalStore(saver.subscribe, saver.getSnapshot);
  const shelves = useMemo(
    () => (libraries.data === undefined || types.data === undefined ? undefined : shelfLibraries(libraries.data, types.data)),
    [libraries.data, types.data],
  );
  const save = useCallback(
    (next: CarouselChoice) => {
      saver.set(next);
    },
    [saver],
  );
  return { choice: state.local ?? choiceOf(me.data), loaded: me.data !== undefined, shelves, save, error: state.error };
}
