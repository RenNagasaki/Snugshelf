import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, renderHook, waitFor } from '@testing-library/react';
import { createElement, type ReactNode } from 'react';
import { afterEach, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import type { ServerEvent } from '../events/sse';
import type { HomeView } from '../ui/items';
import {
  homeOrder,
  homeShelvesKey,
  knownShelves,
  moveShelf,
  positionOf,
  readLegacyShelves,
  shelfHubs,
  shelfKeys,
  switchShelf,
  unshelvedHubs,
  useHomeShelves,
  type HomeShelf,
  type HomeShelves,
} from './shelves';

type Hub = HomeView['hubs'][number];

const hub = (key: string, libraryId: string | null = null): Hub => ({ key, libraryId, items: [] });
const rows = (shelves: readonly HomeShelf[]) => shelves.map((s) => `${s.key}=${s.on ? 'on' : 'off'}`);
const allOn = shelfKeys.map((key) => ({ key, on: true }));

describe('shelfHubs', () => {
  it('drops hubs of switched-off sections and keeps every library row of the others', () => {
    const hubs = [hub('featured'), hub('continue-watching'), hub('recently-added', 'a'), hub('recently-added', 'b'), hub('watchlist')];

    const visible = shelfHubs(hubs, [
      { key: 'continue-watching', on: false },
      { key: 'watchlist', on: false },
      { key: 'featured', on: true },
    ]);

    expect(visible.map((h) => `${h.key}:${h.libraryId ?? ''}`)).toEqual(['featured:', 'recently-added:a', 'recently-added:b']);
  });

  it('keeps hubs without a section switch, e.g. ones a newer server adds', () => {
    expect(shelfHubs([hub('something-new')], [{ key: 'featured', on: false }]).map((h) => h.key)).toEqual(['something-new']);
    expect(unshelvedHubs([hub('featured'), hub('something-new'), hub('watchlist')]).map((h) => h.key)).toEqual(['something-new']);
  });
});

describe('order of the known shelves', () => {
  const stored: HomeShelf[] = [
    { key: 'watchlist', on: false },
    { key: 'app:queue', on: true },
    { key: 'surprise', on: true },
    { key: 'org:news', on: false },
    { key: 'featured', on: true },
  ];

  it('keeps the stored order, drops unknown keys and appends missing known ones in default order, on', () => {
    expect(rows(knownShelves(stored))).toEqual([
      'watchlist=off',
      'surprise=on',
      'featured=on',
      'continue-watching=on',
      'recommendations=on',
      'recently-added=on',
      'next-up=on',
      'soon-deleted=on',
    ]);
  });

  it('home order lists only the switched-on known shelves in that order', () => {
    expect(homeOrder(stored)).toEqual(['surprise', 'featured', 'continue-watching', 'recommendations', 'recently-added', 'next-up', 'soon-deleted']);
    expect(homeOrder([])).toEqual([...shelfKeys]);
  });

  it('moves a shelf past its known neighbour while unknown keys keep their places', () => {
    expect(rows(moveShelf(stored, 'surprise', -1)).slice(0, 5)).toEqual(['surprise=on', 'app:queue=on', 'watchlist=off', 'org:news=off', 'featured=on']);
    expect(rows(moveShelf(stored, 'surprise', 1)).slice(0, 5)).toEqual(['watchlist=off', 'app:queue=on', 'featured=on', 'org:news=off', 'surprise=on']);
  });

  it('a move at either end changes nothing, and a move fills in the missing known shelves', () => {
    expect(rows(moveShelf(stored, 'watchlist', -1))).toEqual(rows([...stored, ...knownShelves(stored).slice(3)]));
    const last = moveShelf([], 'soon-deleted', 1);
    expect(rows(last)).toEqual(rows(allOn));
    expect(positionOf(moveShelf([], 'featured', 1), 'featured')).toBe(2);
    expect(positionOf(stored, 'featured')).toBe(3);
  });

  it('switching keeps unknown keys and the order', () => {
    expect(rows(switchShelf(stored, 'surprise', false)).slice(0, 5)).toEqual(['watchlist=off', 'app:queue=on', 'surprise=off', 'org:news=off', 'featured=on']);
    expect(rows(switchShelf([], 'next-up', false))).toEqual(rows(allOn.map((s) => (s.key === 'next-up' ? { ...s, on: false } : s))));
  });
});

describe('readLegacyShelves', () => {
  const storage = (raw: string | null) => ({ getItem: (key: string) => (key === 'snugshelf-shelves-alice' ? raw : null) });

  it('reads the switches this browser kept, without unknown keys and non-boolean values', () => {
    expect(readLegacyShelves('alice', storage(JSON.stringify({ watchlist: false, 'next-up': 'no', bogus: false })))).toEqual({ watchlist: false });
    expect(readLegacyShelves('bob', storage(JSON.stringify({ watchlist: false })))).toBeNull();
  });

  it('reads an unreadable value as an empty choice', () => {
    expect(readLegacyShelves('alice', storage('{nope'))).toEqual({});
    expect(readLegacyShelves('alice', storage('[false]'))).toEqual({});
    expect(readLegacyShelves('alice', storage('null'))).toEqual({});
  });
});

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

interface Server {
  view: HomeShelves;
  readonly puts: HomeShelf[][];
  hold: Promise<void> | null;
}

function setup(view: HomeShelves) {
  const server: Server = { view, puts: [], hold: null };
  const fetch = async (request: Request) => {
    const path = new URL(request.url).pathname;
    if (path !== '/api/v1/users/me/home-shelves') return json({}, 501);
    if (request.method === 'PUT') {
      const body = (await request.json()) as { shelves: HomeShelf[] };
      server.puts.push(body.shelves);
      if (server.hold !== null) await server.hold;
      server.view = { stored: true, shelves: knownShelves(body.shelves) };
    }
    return json(server.view);
  };
  const listeners = new Set<(event: ServerEvent) => void>();
  const events = {
    subscribe: (listener: (event: ServerEvent) => void) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
  } as unknown as EventHub;
  const emit = (event: ServerEvent) => {
    for (const listener of listeners) listener(event);
  };
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const wrapper = ({ children }: { children: ReactNode }) =>
    createElement(ServicesProvider, { services, children: createElement(QueryClientProvider, { client }, children) });
  return { server, client, wrapper, emit };
}

const shelvesEvent = (shelves: HomeShelf[]): ServerEvent => ({ id: undefined, type: 'home-shelves', data: JSON.stringify({ shelves }) });

describe('useHomeShelves', () => {
  afterEach(() => {
    localStorage.clear();
  });

  it('imports a local choice once in default order when nothing is stored, then drops the local key', async () => {
    localStorage.setItem('snugshelf-shelves-u1', JSON.stringify({ watchlist: false, featured: false }));
    const { server, wrapper } = setup({ stored: false, shelves: allOn });

    const { result, rerender } = renderHook(() => useHomeShelves('u1'), { wrapper });
    await waitFor(() => {
      expect(localStorage.getItem('snugshelf-shelves-u1')).toBeNull();
    });
    rerender();
    renderHook(() => useHomeShelves('u1'), { wrapper });

    expect(server.puts).toHaveLength(1);
    expect(rows(server.puts[0] ?? [])).toEqual(rows(allOn.map((s) => (s.key === 'watchlist' || s.key === 'featured' ? { ...s, on: false } : s))));
    await waitFor(() => {
      expect(rows(result.current.shelves ?? [])).toEqual(rows(server.view.shelves));
    });
    expect(server.view.stored).toBe(true);
  });

  it('drops the local key without importing when the server already stores a list', async () => {
    localStorage.setItem('snugshelf-shelves-u1', JSON.stringify({ watchlist: false }));
    const stored = [{ key: 'watchlist', on: true }, ...allOn.filter((s) => s.key !== 'watchlist')];
    const { server, wrapper } = setup({ stored: true, shelves: stored });

    const { result } = renderHook(() => useHomeShelves('u1'), { wrapper });

    await waitFor(() => {
      expect(result.current.shelves).toBeDefined();
    });
    await waitFor(() => {
      expect(localStorage.getItem('snugshelf-shelves-u1')).toBeNull();
    });
    expect(server.puts).toEqual([]);
    expect(rows(result.current.shelves ?? [])).toEqual(rows(stored));
  });

  it('sends nothing without a local choice and keeps the key of another person', async () => {
    localStorage.setItem('snugshelf-shelves-u2', JSON.stringify({ watchlist: false }));
    const { server, wrapper } = setup({ stored: false, shelves: allOn });

    const { result } = renderHook(() => useHomeShelves('u1'), { wrapper });

    await waitFor(() => {
      expect(result.current.shelves).toBeDefined();
    });
    expect(server.puts).toEqual([]);
    expect(localStorage.getItem('snugshelf-shelves-u2')).not.toBeNull();
  });

  it('takes the list of a home-shelves event, but not while an own save is in flight', async () => {
    const { server, wrapper, emit, client } = setup({ stored: true, shelves: allOn });
    const { result } = renderHook(() => useHomeShelves('u1'), { wrapper });
    await waitFor(() => {
      expect(result.current.shelves).toBeDefined();
    });
    const fromOtherTab = [{ key: 'soon-deleted', on: false }, ...allOn.filter((s) => s.key !== 'soon-deleted')];

    act(() => {
      emit(shelvesEvent(fromOtherTab));
    });
    await waitFor(() => {
      expect(rows(result.current.shelves ?? [])).toEqual(rows(fromOtherTab));
    });

    let release: () => void = () => undefined;
    server.hold = new Promise((resolve) => {
      release = resolve;
    });
    const own = switchShelf(fromOtherTab, 'featured', false);
    act(() => {
      result.current.save(own);
    });
    act(() => {
      emit(shelvesEvent(allOn));
    });
    expect(rows(client.getQueryData<HomeShelves>(homeShelvesKey)?.shelves ?? [])).toEqual(rows(fromOtherTab));
    expect(rows(result.current.shelves ?? [])).toEqual(rows(own));
    act(() => {
      release();
    });
    await waitFor(() => {
      expect(client.getQueryData<HomeShelves>(homeShelvesKey)?.shelves.find((s) => s.key === 'featured')?.on).toBe(false);
    });
    expect(rows(result.current.shelves ?? [])).toEqual(rows(own));
  });
});
