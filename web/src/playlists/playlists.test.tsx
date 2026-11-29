import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { PlaylistPage } from '../pages/playlists';
import type { ItemCard } from '../ui/items';
import { moveEntry, nextEntry, type PlaylistView } from './api';

const userState = { watched: false, playCount: 0, favorite: false, watchlist: false, rating: null, lastPlayedAt: null, positionTicks: 0, unwatchedCount: null };
const card = (id: string): ItemCard => ({
  id, libraryId: 'lib', kind: 'episode', title: `Title ${id}`, year: null, indexNumber: null, parentIndexNumber: null, showId: null,
  showTitle: null, poster: null, userState,
});
const view = (ids: string[]): PlaylistView => ({
  id: 'p1', name: 'Evening', version: 3, updatedAt: '2026-11-28T00:00:00Z', entries: ids.map((i) => ({ entryId: `e-${i}`, item: card(i) })),
});

describe('nextEntry', () => {
  it('takes the entry after the current item, null at the end or when the item is missing', () => {
    const list = view(['a', 'b', 'c']);
    expect(nextEntry(list, 'a')?.item.id).toBe('b');
    expect(nextEntry(list, 'c')).toBeNull();
    expect(nextEntry(list, 'x')).toBeNull();
  });
});

describe('moveEntry', () => {
  it('moves one place up or down and stays put at the edges', () => {
    expect(moveEntry(['1', '2', '3'], '3', -1)).toEqual(['1', '3', '2']);
    expect(moveEntry(['1', '2', '3'], '1', 1)).toEqual(['2', '1', '3']);
    expect(moveEntry(['1', '2', '3'], '1', -1)).toEqual(['1', '2', '3']);
    expect(moveEntry(['1', '2', '3'], '3', 1)).toEqual(['1', '2', '3']);
    expect(moveEntry(['1', '2'], 'x', 1)).toEqual(['1', '2']);
  });
});

const signedIn: AuthState = { status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd1' };

function services(fetch: (request: Request) => Promise<Response>): AppServices {
  const session = { subscribe: () => () => undefined, getState: () => signedIn } as unknown as AuthSession;
  return { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events: { subscribe: () => () => undefined } as unknown as EventHub };
}

const json = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }));

async function renderPage(fetch: (request: Request) => Promise<Response>) {
  const root = createRootRoute({ component: () => <Outlet /> });
  const page = createRoute({ getParentRoute: () => root, path: '/playlists/$id', component: () => <PlaylistPage id="p1" /> });
  const other = createRoute({ getParentRoute: () => root, path: '/playlists', component: () => <p>list</p> });
  const router = createRouter({ routeTree: root.addChildren([page, other]), history: createMemoryHistory({ initialEntries: ['/playlists/p1'] }) });
  render(
    <ServicesProvider services={services(fetch)}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  await act(async () => {
    await router.load();
  });
  return router;
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('PlaylistPage', () => {
  it('moves an entry down with the full new order and shows the answer', async () => {
    const bodies: unknown[] = [];
    await renderPage(async (request) => {
      if (request.method === 'PUT') {
        bodies.push(await request.json());
        return json(view(['b', 'a', 'c']));
      }
      return json(view(['a', 'b', 'c']));
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Move Title a down' }));
    await waitFor(() => {
      expect(screen.getAllByRole('listitem').map((li) => li.textContent)).toEqual([expect.stringContaining('Title b'), expect.stringContaining('Title a'), expect.stringContaining('Title c')]);
    });
    expect(bodies).toEqual([{ entryIds: ['e-b', 'e-a', 'e-c'] }]);
    expect(screen.getByRole('button', { name: 'Move Title c down' }).hasAttribute('disabled')).toBe(true);
    expect(screen.getByRole('link', { name: /Play all/ }).getAttribute('href')).toBe('/play/b?playlist=p1');
  });

  it('deletes only after the second click and goes back to the list', async () => {
    const methods: string[] = [];
    const router = await renderPage((request) => {
      methods.push(request.method);
      return request.method === 'DELETE' ? Promise.resolve(new Response(null, { status: 204 })) : json(view(['a']));
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Delete playlist' }));
    expect(methods).not.toContain('DELETE');
    fireEvent.click(screen.getByRole('button', { name: 'Yes, delete playlist' }));
    await waitFor(() => {
      expect(router.state.location.pathname).toBe('/playlists');
    });
    expect(methods.filter((m) => m === 'DELETE')).toHaveLength(1);
  });

  it('shows the error of a stale order', async () => {
    await renderPage((request) =>
      request.method === 'PUT' ? json({ code: 'playlist.order_invalid', status: 400, title: 'x' }, 400) : json(view(['a', 'b'])),
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Move Title b up' }));
    expect((await screen.findByRole('alert')).textContent).toContain('changed in the meantime');
  });
});
