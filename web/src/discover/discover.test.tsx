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
import { nav } from '../routes/discover';
import { rootRoute } from '../routes/root';
import { parseDiscoverSearch, type DiscoverListsView } from './catalogueLists';
import type { DiscoverEntry } from './discover';
import { bookProvider, noLists, tmdbLists, tmdbProvider } from './testCatalogueLists';
import { WatchlistWishes } from './WatchlistWishes';

const json = (body: unknown, status = 200) => new Response(status === 204 ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const problem = (status: number, code: string) => new Response(JSON.stringify({ status, code }), { status, headers: { 'Content-Type': 'application/problem+json' } });

function entry(over: Partial<DiscoverEntry>): DiscoverEntry {
  return { kind: 'movie', catalogueId: 'tmdb:1', title: 'T', year: 2026, overview: null, posterUrl: null, rating: null, itemId: null, watchlist: false, ...over };
}

type Call = { method: string; path: string; search: string; body: unknown };

const lastList = (calls: readonly Call[]) => calls.filter((c) => c.path === '/api/v1/discover').at(-1);
const query = (call: Call | undefined) => new URLSearchParams(call?.search).toString();

function renderAt(path: string, routes: Record<string, unknown>, calls: Call[], lists: DiscoverListsView | Response = tmdbLists) {
  const fetch = async (request: Request) => {
    const url = new URL(request.url);
    const text = request.method === 'GET' ? '' : await request.text();
    calls.push({ method: request.method, path: url.pathname, search: url.search, body: text === '' ? null : JSON.parse(text) as unknown });
    if (request.method === 'DELETE') return json(null, 204);
    if (request.method === 'PUT') return json(entry({ watchlist: true }));
    if (url.pathname === '/api/v1/discover/lists') return lists instanceof Response ? lists.clone() : json(lists);
    const body = routes[url.pathname];
    if (body instanceof Response) return body.clone();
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
  const sidebar = createRoute({
    getParentRoute: () => rootRoute,
    path: '/sidebar',
    component: function Sidebar() {
      const entry = nav[0];
      const links = entry !== undefined && 'useLinks' in entry ? entry.useLinks() : [];
      return <ul aria-label="links">{links.map((l) => <li key={l.key}>{l.placeholder === true ? 'placeholder' : l.label}</li>)}</ul>;
    },
  });
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const router = createRouter({
    routeTree: rootRoute.addChildren([discover, wishes, item, sidebar]),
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

const listPage = { items: [entry({ catalogueId: 'tmdb:550', title: 'Fight Club' })], page: 1, totalPages: 1 };

describe('Discover (D127, D169 (6))', () => {
  it('keeps provider and list key, or the legacy values of an old link, and drops malformed values', () => {
    expect(parseDiscoverSearch({ provider: 'tmdb', list: 'shows.popular.series', category: 'anime', kind: 'movie' })).toEqual({ provider: 'tmdb', list: 'shows.popular.series' });
    expect(parseDiscoverSearch({ category: 'anime', list: 'upcoming', kind: 'movie' })).toEqual({ category: 'anime', list: 'upcoming', kind: 'movie' });
    expect(parseDiscoverSearch({ provider: 'TMDB!', list: 3, category: '' })).toEqual({});
    expect(parseDiscoverSearch({ provider: 'a'.repeat(33), list: 'new-books' })).toEqual({ list: 'new-books' });
  });

  it('lists titles, marks those on the shelf, switches group, kind and list and loads more pages', async () => {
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
    expect(query(calls.find((c) => c.path === '/api/v1/discover'))).toBe('provider=tmdb&list=movies.trending.movie&page=1');
    expect(screen.queryByRole('group', { name: 'Source' })).toBeNull();
    expect(screen.queryByRole('group', { name: 'Kind' })).toBeNull();
    expect(within(screen.getByRole('group', { name: 'Category' })).getAllByRole('button').map((b) => b.textContent)).toEqual(['Movies', 'Shows', 'Anime']);
    expect(within(screen.getByRole('group', { name: 'List' })).getAllByRole('button').map((b) => b.textContent)).toEqual(['Trending', 'Popular', 'Top rated', 'In cinemas', 'Coming soon']);
    expect(screen.getByText('Lists, titles and posters from TMDB.')).toBeDefined();

    const more = screen.getByRole('button', { name: 'Load more' });
    expect([more.textContent, more.getAttribute('data-tip'), more.querySelector('path')?.getAttribute('d')]).toEqual(['', 'Load more', iconPaths.chevronDown]);
    fireEvent.click(more);
    await waitFor(() => {
      expect(lastList(calls)?.search).toContain('page=2');
    });

    fireEvent.click(within(screen.getByRole('group', { name: 'List' })).getByRole('button', { name: 'Popular' }));
    await waitFor(() => {
      expect(router.state.location.search).toEqual({ provider: 'tmdb', list: 'movies.popular.movie' });
    });
    fireEvent.click(within(screen.getByRole('group', { name: 'Category' })).getByRole('button', { name: 'Anime' }));
    await waitFor(() => {
      expect(router.state.location.search).toEqual({ provider: 'tmdb', list: 'anime.popular.series' });
    });
    expect(within(screen.getByRole('group', { name: 'List' })).getAllByRole('button').map((b) => b.textContent)).toEqual(['Trending', 'Popular', 'Top rated', 'On the air', 'New soon']);
    const kinds = screen.getByRole('group', { name: 'Kind' });
    expect(within(kinds).getAllByRole('button').map((b) => [b.textContent, b.getAttribute('aria-pressed')])).toEqual([['Series', 'true'], ['Films', 'false']]);
    fireEvent.click(within(kinds).getByRole('button', { name: 'Films' }));
    await waitFor(() => {
      expect(query(lastList(calls))).toBe('provider=tmdb&list=anime.popular.movie&page=1');
    });
    fireEvent.click(within(screen.getByRole('group', { name: 'Category' })).getByRole('button', { name: 'Movies' }));
    await waitFor(() => {
      expect(router.state.location.search).toEqual({ provider: 'tmdb', list: 'movies.popular.movie' });
    });
    fireEvent.click(within(screen.getByRole('group', { name: 'List' })).getByRole('button', { name: 'Trending' }));
    await waitFor(() => {
      expect(router.state.location.search).toEqual({});
    });
  });

  it.each([
    ['/discover?category=anime&list=upcoming&kind=movie', { provider: 'tmdb', list: 'anime.upcoming.movie' }],
    ['/discover?category=shows&kind=movie', { provider: 'tmdb', list: 'shows.trending.series' }],
    ['/discover?list=popular', { provider: 'tmdb', list: 'movies.popular.movie' }],
    ['/discover?category=movies&list=trending&kind=movie', {}],
    ['/discover?category=books', {}],
    ['/discover?provider=tmdb&list=movies.unknown.movie', {}],
  ])('replaces the old or unknown link %s with its list', async (path, search) => {
    const calls: Call[] = [];
    const router = renderAt(path, { '/api/v1/discover': listPage }, calls);
    await screen.findByRole('list', { name: 'Titles' });
    await waitFor(() => {
      expect(router.state.location.search).toEqual(search);
    });
    const key = 'list' in search ? search.list : 'movies.trending.movie';
    expect(query(lastList(calls))).toBe(`provider=tmdb&list=${key}&page=1`);
    expect(calls.filter((c) => c.path === '/api/v1/discover').every((c) => new URLSearchParams(c.search).get('category') === null)).toBe(true);
  });

  it('without an active catalogue provider says Discover is not set up and asks no list', async () => {
    const calls: Call[] = [];
    renderAt('/discover', { '/api/v1/discover': listPage }, calls, noLists);
    expect(await screen.findByText('Browse is not set up on this server.')).toBeDefined();
    expect(screen.queryByRole('group', { name: 'List' })).toBeNull();
    expect(calls.map((c) => c.path).filter((p) => p.startsWith('/api/v1/discover'))).toEqual(['/api/v1/discover/lists']);
  });

  it('draws a list answering 409 feature.unavailable as absent Discover, not as an error', async () => {
    renderAt('/discover', { '/api/v1/discover': problem(409, 'feature.unavailable') }, []);
    expect(await screen.findByText('Browse is not set up on this server.')).toBeDefined();
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('with two providers offers the provider choice and the second provider\'s list', async () => {
    const calls: Call[] = [];
    const router = renderAt('/discover', { '/api/v1/discover': listPage }, calls, { providers: [tmdbProvider, bookProvider] });
    const providers = await screen.findByRole('group', { name: 'Source' });
    expect(within(providers).getAllByRole('button').map((b) => [b.textContent, b.getAttribute('aria-pressed')])).toEqual([['TMDB', 'true'], ['BookDB', 'false']]);
    fireEvent.click(within(providers).getByRole('button', { name: 'BookDB' }));
    await waitFor(() => {
      expect(router.state.location.search).toEqual({ provider: 'bookdb', list: 'new-books' });
    });
    expect(query(lastList(calls))).toBe('provider=bookdb&list=new-books&page=1');
    expect(screen.queryByRole('group', { name: 'Category' })).toBeNull();
    expect(within(screen.getByRole('group', { name: 'List' })).getAllByRole('button').map((b) => b.textContent)).toEqual(['New books']);
    expect(await screen.findByText('Lists, titles and posters from BookDB.')).toBeDefined();
  });

  it('has the sidebar entry only while a provider has a Discover list', async () => {
    renderAt('/sidebar', {}, []);
    const links = await screen.findByRole('list', { name: 'links' });
    await waitFor(() => {
      expect(within(links).getAllByRole('listitem').map((li) => li.textContent)).toEqual(['Browse']);
    });
    cleanup();
    renderAt('/sidebar', {}, [], noLists);
    const none = await screen.findByRole('list', { name: 'links' });
    await waitFor(() => {
      expect(within(none).queryAllByRole('listitem')).toHaveLength(0);
    });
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
