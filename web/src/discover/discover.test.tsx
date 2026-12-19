import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { collectSlots } from '../item/slots';
import { iconPaths } from '../ui/icons';
import { DiscoverPage } from '../pages/discover';
import { rootRoute } from '../routes/root';
import { parseDiscoverSearch, type DiscoverEntry } from './discover';
import { WatchlistWishes } from './WatchlistWishes';

const json = (body: unknown, status = 200) => new Response(status === 204 ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function entry(over: Partial<DiscoverEntry>): DiscoverEntry {
  return { kind: 'movie', catalogueId: 'tmdb:1', title: 'T', year: 2026, overview: null, posterUrl: null, rating: null, itemId: null, watchlist: false, ...over };
}

type Call = { method: string; path: string; search: string; body: unknown };

const lastList = (calls: readonly Call[]) => calls.filter((c) => c.path === '/api/v1/discover').at(-1);

function renderAt(path: string, routes: Record<string, unknown>, calls: Call[]) {
  const fetch = async (request: Request) => {
    const url = new URL(request.url);
    const text = request.method === 'GET' ? '' : await request.text();
    calls.push({ method: request.method, path: url.pathname, search: url.search, body: text === '' ? null : JSON.parse(text) as unknown });
    if (request.method === 'DELETE') return json(null, 204);
    if (request.method === 'PUT') return json(entry({ watchlist: true }));
    const body = routes[url.pathname];
    return body === undefined ? json({ code: 'x', status: 404 }, 404) : json(body);
  };
  const state: AuthState = { status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  const services: AppServices = { baseUrl: '/base', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events: { subscribe: () => () => undefined } as unknown as EventHub };
  const discover = createRoute({
    getParentRoute: () => rootRoute,
    path: '/discover',
    validateSearch: parseDiscoverSearch,
    component: function D() {
      return <DiscoverPage search={discover.useSearch()} />;
    },
  });
  const wishes = createRoute({ getParentRoute: () => rootRoute, path: '/wishes', component: WatchlistWishes });
  const item = createRoute({ getParentRoute: () => rootRoute, path: '/item/$id', component: () => <h2>item</h2> });
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const router = createRouter({
    routeTree: rootRoute.addChildren([discover, wishes, item]),
    history: createMemoryHistory({ initialEntries: [path] }),
    context: { nav: [], slots: collectSlots([]), queryClient, services },
  });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={queryClient}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return router;
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('Discover (D127)', () => {
  it('keeps only known search values and drops the defaults', () => {
    expect(parseDiscoverSearch({ category: 'anime', list: 'upcoming', kind: 'movie' })).toEqual({ category: 'anime', list: 'upcoming', kind: 'movie' });
    expect(parseDiscoverSearch({ category: 'movies', list: 'trending', kind: 'movie' })).toEqual({});
    expect(parseDiscoverSearch({ category: 'books', list: 'all', kind: 'x' })).toEqual({});
    expect(parseDiscoverSearch({ category: 'shows', kind: 'movie' })).toEqual({ category: 'shows' });
  });

  it('lists titles, marks those on the shelf, switches category and loads more pages', async () => {
    const calls: Call[] = [];
    const page = {
      items: [entry({ catalogueId: 'tmdb:603', title: 'The Matrix', rating: 82, itemId: 'i1', watchlist: true }), entry({ catalogueId: 'tmdb:550', title: 'Fight Club' })],
      page: 1,
      totalPages: 2,
    };
    const router = renderAt('/discover', { '/api/v1/discover': page }, calls);
    const grid = await screen.findByRole('list', { name: 'Titles' });
    expect(within(grid).getByText('2026 · ★ 8.2')).toBeDefined();
    expect(within(grid).getByRole('link', { name: 'Open The Matrix' }).getAttribute('href')).toBe('/item/i1');
    expect(within(grid).getAllByText('On your shelf')).toHaveLength(1);
    expect(new URLSearchParams(calls.find((c) => c.path === '/api/v1/discover')?.search).toString()).toBe('category=movies&list=trending&kind=movie&page=1');

    const more = screen.getByRole('button', { name: 'Load more' });
    expect([more.textContent, more.getAttribute('data-tip'), more.querySelector('path')?.getAttribute('d')]).toEqual(['', 'Load more', iconPaths.chevronDown]);
    fireEvent.click(more);
    await waitFor(() => {
      expect(lastList(calls)?.search).toContain('page=2');
    });

    fireEvent.click(within(screen.getByRole('group', { name: 'Category' })).getByRole('button', { name: 'Anime' }));
    await waitFor(() => {
      expect(router.state.location.search).toEqual({ category: 'anime' });
    });
    expect(within(screen.getByRole('group', { name: 'List' })).getByRole('button', { name: 'On the air' })).toBeDefined();
    fireEvent.click(within(screen.getByRole('group', { name: 'Kind' })).getByRole('button', { name: 'Films' }));
    await waitFor(() => {
      expect(lastList(calls)?.search).toContain('category=anime');
    });
    expect(new URLSearchParams(lastList(calls)?.search).get('kind')).toBe('movie');
  });

  it('links poster and title of a card without an item to the detail page, a card on the shelf to its item', async () => {
    const page = { items: [entry({ kind: 'show', catalogueId: 'tmdb:1399', title: 'Game of Thrones' }), entry({ catalogueId: 'tmdb:603', title: 'The Matrix', itemId: 'i1' })], page: 1, totalPages: 1 };
    renderAt('/discover', { '/api/v1/discover': page }, []);
    const grid = await screen.findByRole('list', { name: 'Titles' });
    const [wish, shelved] = within(grid).getAllByRole('article');
    if (wish === undefined || shelved === undefined) throw new Error('two cards expected');
    expect([...wish.querySelectorAll('a')].map((a) => a.getAttribute('href'))).toEqual(['/discover/show/tmdb%3A1399', '/discover/show/tmdb%3A1399']);
    expect(within(wish).getByRole('link', { name: 'Game of Thrones' }).closest('h3')?.className).toBe('discover-title');
    expect([...shelved.querySelectorAll('a')].map((a) => a.getAttribute('href'))).toEqual(['/item/i1']);
    expect(within(shelved).getByRole('heading', { level: 3 }).textContent).toBe('The Matrix');
  });

  it('marks a title outside the shelf as a wish and a title on the shelf at its item', async () => {
    const calls: Call[] = [];
    const page = { items: [entry({ catalogueId: 'tmdb:550', title: 'Fight Club' }), entry({ catalogueId: 'tmdb:603', title: 'The Matrix', itemId: 'i1', watchlist: true })], page: 1, totalPages: 1 };
    renderAt('/discover', { '/api/v1/discover': page }, calls);
    const wish = await screen.findByRole('button', { name: 'Put Fight Club on the to-watch shelf' });
    const shelved = screen.getByRole('button', { name: 'Take The Matrix off the to-watch shelf' });
    const look = (button: HTMLElement) => [button.textContent, button.getAttribute('aria-pressed'), button.querySelector('path')?.getAttribute('d'), button.querySelector('svg')?.getAttribute('fill')];
    expect(look(wish)).toEqual(['', 'false', iconPaths.bookmark, 'none']);
    expect(look(shelved)).toEqual(['', 'true', iconPaths.bookmark, 'currentColor']);
    expect(wish.hasAttribute('title')).toBe(false);
    fireEvent.click(wish);
    await waitFor(() => {
      expect(calls.some((c) => c.method === 'PUT')).toBe(true);
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Take The Matrix off the to-watch shelf' }));
    await waitFor(() => {
      expect(calls.filter((c) => c.method !== 'GET')).toHaveLength(2);
    });
    expect(calls.filter((c) => c.method !== 'GET')).toEqual([
      { method: 'PUT', path: '/api/v1/discover/watchlist', search: '', body: { kind: 'movie', catalogueId: 'tmdb:550' } },
      { method: 'PUT', path: '/api/v1/items/i1/state', search: '', body: { watched: null, favorite: null, rating: null, clearRating: null, watchlist: false } },
    ]);
  });

  it('watchlist section lists wishes and removes one at once', async () => {
    const calls: Call[] = [];
    renderAt('/wishes', { '/api/v1/discover/watchlist': [entry({ kind: 'show', catalogueId: 'tmdb:1399', title: 'Game of Thrones', watchlist: true })] }, calls);
    const list = await screen.findByRole('list', { name: 'Not on the shelf yet' });
    fireEvent.click(within(list).getByRole('button', { name: 'Take Game of Thrones off the to-watch shelf' }));
    await waitFor(() => {
      expect(calls.some((c) => c.method === 'DELETE' && c.path === '/api/v1/discover/watchlist/show/tmdb%3A1399')).toBe(true);
    });
  });
});
