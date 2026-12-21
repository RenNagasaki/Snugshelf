import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { collectSlots } from '../item/slots';
import { rootRoute, type NavEntry } from '../routes/root';
import { nav as itemStateNav, slots as itemStateSlots } from '../routes/item-state';
import { slots as searchSlots } from '../routes/search';
import { StateListPage } from './StateList';
import { withLibraryApi } from '../ui/testLibraryTypes';
import type { DiscoverListsView } from '../discover/catalogueLists';
import { noLists, tmdbLists } from '../discover/testCatalogueLists';

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });

const userState = { watched: false, playCount: 0, favorite: false, rating: null, lastPlayedAt: null, positionTicks: 0, unwatchedCount: null, watchlist: false };

function card(id: string, title: string, over: Partial<typeof userState>) {
  return { id, libraryId: 'lib', kind: 'movie', title, year: null, indexNumber: null, parentIndexNumber: null, showId: null, showTitle: null, poster: null, userState: { ...userState, ...over } };
}

function renderAt(
  path: string,
  role: 'admin' | 'user',
  requests: string[] = [],
  items: unknown[] = [card('a', 'Arrival', { watchlist: true }), card('b', 'Brazil', { favorite: true })],
  lists: DiscoverListsView = tmdbLists,
) {
  const state: AuthState = { status: 'signedIn', userId: 'u1', role, deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  const fetch = (request: Request) => {
    const url = new URL(request.url);
    if (url.pathname === '/api/v1/items') {
      requests.push(url.search);
      // Eine Karte, die der Server noch liefert, deren Merker der User gerade entfernt hat: bleibt unsichtbar.
      return Promise.resolve(json({ items, nextCursor: null }));
    }
    if (url.pathname === '/api/v1/discover/lists') return Promise.resolve(json(lists));
    return Promise.resolve(json(url.pathname === '/api/v1/users/me' ? { name: 'Ada' } : {}));
  };
  const services: AppServices = { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryApi(fetch) }), events: { subscribe: () => () => undefined } as unknown as EventHub };
  const nav: readonly NavEntry[] = [...itemStateNav, { order: 10, group: 'admin', visible: 'admin', Link: () => null }];
  const watchlist = createRoute({ getParentRoute: () => rootRoute, path: '/watchlist', component: () => <StateListPage list="watchlist" /> });
  const favorites = createRoute({ getParentRoute: () => rootRoute, path: '/favorites', component: () => <StateListPage list="favorites" /> });
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const router = createRouter({
    routeTree: rootRoute.addChildren([watchlist, favorites]),
    history: createMemoryHistory({ initialEntries: [path] }),
    context: { nav, slots: collectSlots([searchSlots, itemStateSlots]), queryClient, services },
  });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={queryClient}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return queryClient;
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('Merkliste und Favoriten (D127)', () => {
  it('sidebar lists watchlist and favorites, the open list marked as current', async () => {
    renderAt('/watchlist', 'admin');
    const nav = await screen.findByRole('navigation', { name: 'Main navigation' });
    const watchlist = await within(nav).findByRole('link', { name: 'To-watch shelf' });
    expect(watchlist.getAttribute('aria-current')).toBe('page');
    expect(within(nav).getByRole('link', { name: 'Top shelf' }).getAttribute('href')).toBe('/favorites');
  });

  it('watchlist page asks for the own watchlist newest first and hides cards no longer marked', async () => {
    const requests: string[] = [];
    renderAt('/watchlist', 'user', requests);
    const grid = await screen.findByRole('list', { name: 'To-watch shelf' });
    expect(within(grid).getByRole('link', { name: /Arrival/ })).toBeDefined();
    expect(within(grid).queryByRole('link', { name: /Brazil/ })).toBeNull();
    expect(new URLSearchParams(requests[0])).toEqual(new URLSearchParams('limit=100&watchlist=true&sort=watchlistAddedAt&desc=true'));
  });

  it('empty list says so, explains how to fill it and links to browsing', async () => {
    renderAt('/favorites', 'user', [], []);
    expect(await screen.findByText('This shelf is empty.')).toBeDefined();
    expect(screen.getByText('Put a title on the top shelf from its page.')).toBeDefined();
    expect((await screen.findByRole('link', { name: 'Go browsing' })).getAttribute('href')).toBe('/discover');
    expect(screen.queryByRole('list', { name: 'Top shelf' })).toBeNull();
  });

  it('empty list without Discover (no catalogue list) leaves the browsing link out', async () => {
    const client = renderAt('/watchlist', 'user', [], [], noLists);
    expect(await screen.findByText('This shelf is empty.')).toBeDefined();
    await waitFor(() => {
      expect(client.getQueryState(['catalogue-lists'])?.status).toBe('success');
    });
    expect(screen.queryByRole('link', { name: 'Go browsing' })).toBeNull();
  });

  it('favorites page asks for favorites only', async () => {
    const requests: string[] = [];
    renderAt('/favorites', 'user', requests);
    const grid = await screen.findByRole('list', { name: 'Top shelf' });
    expect(within(grid).getByRole('link', { name: /Brazil/ })).toBeDefined();
    expect(within(grid).queryByRole('link', { name: /Arrival/ })).toBeNull();
    expect(new URLSearchParams(requests[0]).get('favorite')).toBe('true');
    expect(new URLSearchParams(requests[0]).has('watchlist')).toBe(false);
  });
});
