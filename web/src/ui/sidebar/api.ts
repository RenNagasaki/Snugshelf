import { useQueryClient, type QueryClient } from '@tanstack/react-query';
import { useCallback, useEffect, useMemo, useSyncExternalStore } from 'react';
import { unwrap, type ApiClient } from '../../api/client';
import type { components } from '../../api/schema.gen';
import { useServices } from '../../app/context';
import type { ServerEvent } from '../../events/sse';
import { useMe } from '../me';
import { browserStorage } from '../storage';

type Me = components['schemas']['UserView'];

/** Client event of the own sidebar order (server `ClientEventTypes.SidebarOrder`, D150). */
export const sidebarOrderEvent = 'sidebar-order';

/** Wait after the last move before the order is sent, so a row of quick moves is one request. */
export const saveDelayMs = 400;

const storagePrefix = 'snugshelf-sidebar-order-';

interface Remembered {
  readonly order: readonly string[];
  readonly pending: boolean;
}

/** Last order shown on this browser; `pending` while it may not have reached the server yet. */
export function readRemembered(userId: string, storage: Pick<Storage, 'getItem'> | null = browserStorage()): Remembered | null {
  try {
    const raw = storage?.getItem(storagePrefix + userId) ?? null;
    if (raw === null) return null;
    const value: unknown = JSON.parse(raw);
    if (typeof value !== 'object' || value === null) return null;
    const { order, pending } = value as { order?: unknown; pending?: unknown };
    if (!Array.isArray(order) || !order.every((k) => typeof k === 'string')) return null;
    return { order: order, pending: pending === true };
  } catch {
    return null;
  }
}

export function remember(userId: string, value: Remembered, storage: Pick<Storage, 'setItem'> | null = browserStorage()): void {
  try {
    storage?.setItem(storagePrefix + userId, JSON.stringify(value));
  } catch {
    // Private mode or full storage: the first render then waits for the server order.
  }
}

/**
 * Sends the sidebar order of one user: debounced, one request in flight, the latest order after it. Lives per
 * `QueryClient`, not per component, so leaving the reorder mode or the main sidebar does not drop a save. While it is
 * busy, `local` is the order to show; an event or a refetch of `/users/me` does not replace it.
 */
export class SidebarSaver {
  private readonly listeners = new Set<() => void>();
  private timer: ReturnType<typeof setTimeout> | undefined;
  private wanted: readonly string[] | null = null;
  private inFlight = false;
  private snapshot: { readonly local: readonly string[] | null; readonly error: unknown } = { local: null, error: null };

  constructor(
    private readonly client: QueryClient,
    private readonly api: ApiClient,
    private readonly userId: string,
    private readonly storage: Pick<Storage, 'setItem'> | null = browserStorage(),
  ) {}

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  getSnapshot = () => this.snapshot;

  get busy(): boolean {
    return this.snapshot.local !== null;
  }

  /** Show `order` at once and send it after `saveDelayMs`. */
  set(order: readonly string[]): void {
    this.wanted = order;
    remember(this.userId, { order, pending: true }, this.storage);
    this.update({ local: order, error: null });
    clearTimeout(this.timer);
    this.timer = setTimeout(() => {
      this.flush();
    }, saveDelayMs);
  }

  /** Send a waiting order now (Done, Escape, leaving the reorder mode). */
  flush(): void {
    clearTimeout(this.timer);
    this.timer = undefined;
    if (this.inFlight || this.wanted === null) return;
    const order = this.wanted;
    this.wanted = null;
    this.inFlight = true;
    void this.send(order);
  }

  private async send(order: readonly string[]): Promise<void> {
    let stored: readonly string[] | null = null;
    let error: unknown = null;
    try {
      stored = unwrap(await this.api.PUT('/api/v1/users/me/sidebar-order', { body: { order: [...order] } })).order;
    } catch (e) {
      error = e;
    }
    this.inFlight = false;
    if (this.wanted !== null) {
      this.flush();
      return;
    }
    if (stored !== null) {
      this.client.setQueryData<Me>(['users', 'me'], (me) => (me === undefined ? me : { ...me, sidebarOrder: [...stored] }));
      remember(this.userId, { order: stored, pending: false }, this.storage);
      this.update({ local: null, error: null });
    } else {
      // The server keeps its last order: show it again with the error.
      remember(this.userId, { order: this.serverOrder(), pending: false }, this.storage);
      this.update({ local: null, error });
    }
  }

  private serverOrder(): readonly string[] {
    return this.client.getQueryData<Me>(['users', 'me'])?.sidebarOrder ?? [];
  }

  private update(snapshot: SidebarSaver['snapshot']): void {
    this.snapshot = snapshot;
    for (const listener of this.listeners) listener();
  }
}

const savers = new WeakMap<QueryClient, Map<string, SidebarSaver>>();

export function saverFor(client: QueryClient, api: ApiClient, userId: string): SidebarSaver {
  let perUser = savers.get(client);
  if (perUser === undefined) {
    perUser = new Map();
    savers.set(client, perUser);
  }
  let saver = perUser.get(userId);
  if (saver === undefined) {
    saver = new SidebarSaver(client, api, userId);
    perUser.set(userId, saver);
  }
  return saver;
}

/** `sidebar-order` events of other tabs and devices into `/users/me`, unless an own save is still pending. */
export function bindSidebarEvents(events: { subscribe(listener: (event: ServerEvent) => void): () => void }, client: QueryClient): () => void {
  return events.subscribe((event) => {
    if (event.type !== sidebarOrderEvent) return;
    const me = client.getQueryData<Me>(['users', 'me']);
    if (me === undefined || savers.get(client)?.get(me.id)?.busy === true) return;
    let order: unknown;
    try {
      order = (JSON.parse(event.data) as { order?: unknown }).order;
    } catch {
      return;
    }
    if (!Array.isArray(order) || !order.every((k) => typeof k === 'string')) return;
    client.setQueryData<Me>(['users', 'me'], { ...me, sidebarOrder: order });
    remember(me.id, { order: order, pending: false });
  });
}

/**
 * Sidebar order of the signed-in user: the pending local order, else the server's, else (while `/users/me` loads)
 * the last one shown on this browser. `save` sends a new order. A remembered order that never reached the server
 * (reload inside the debounce) is sent once on start.
 */
export function useSidebarOrder(userId: string) {
  const { api } = useServices();
  const me = useMe();
  const client = useQueryClient();
  const saver = useMemo(() => saverFor(client, api, userId), [client, api, userId]);
  const state = useSyncExternalStore(saver.subscribe, saver.getSnapshot);
  const remembered = useMemo(() => readRemembered(userId), [userId]);
  const loaded = me.data !== undefined;
  useEffect(() => {
    if (loaded && remembered?.pending === true && !saver.busy) {
      saver.set(remembered.order);
      saver.flush();
    }
  }, [loaded, remembered, saver]);
  const server = me.data?.sidebarOrder;
  useEffect(() => {
    if (server !== undefined && server !== null && !saver.busy) remember(userId, { order: server, pending: false });
  }, [server, saver, userId]);
  const order = state.local ?? server ?? (me.isPending ? remembered?.order : undefined) ?? [];
  const save = useCallback(
    (next: readonly string[]) => {
      saver.set(next);
    },
    [saver],
  );
  const flush = useCallback(() => {
    saver.flush();
  }, [saver]);
  return { order, save, flush, error: state.error };
}
