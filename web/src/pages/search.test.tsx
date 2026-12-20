import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import type { ItemCard } from '../ui/items';
import { SearchBox, SearchPage, searchDelayMs, searchInputId, setSearchTerm } from './search';
import { withLibraryApi } from '../ui/testLibraryTypes';

const userState = { watched: false, playCount: 0, favorite: false, watchlist: false, rating: null, lastPlayedAt: null, positionTicks: 0, unwatchedCount: null };

function card(id: string, title: string): ItemCard {
  return {
    id, libraryId: 'lib-1', kind: 'movie', title, year: 2008, indexNumber: null, parentIndexNumber: null, showId: null, showTitle: null,
    poster: null, userState,
  };
}

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function services(fetch: (request: Request) => Promise<Response>, libraries: readonly unknown[] = []): AppServices {
  const state: AuthState = { status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  return { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryApi(fetch, libraries) }), events: {} as unknown as EventHub };
}

function renderSearch(fetch: (request: Request) => Promise<Response>, path = '/search', libraries: readonly unknown[] = []) {
  const root = createRootRoute({
    component: () => (
      <>
        <SearchBox />
        <Outlet />
      </>
    ),
  });
  const search = createRoute({
    getParentRoute: () => root,
    path: '/search',
    validateSearch: (s: Record<string, unknown>): { q?: string } => (typeof s.q === 'string' ? { q: s.q } : {}),
    component: function R() {
      const { q } = search.useSearch();
      return <SearchPage {...(q === undefined ? {} : { q })} />;
    },
  });
  const item = createRoute({
    getParentRoute: () => root,
    path: '/item/$id',
    component: function I() {
      const { id } = item.useParams();
      return <p>item {id}</p>;
    },
  });
  const home = createRoute({ getParentRoute: () => root, path: '/', component: () => <p>home</p> });
  const router = createRouter({
    routeTree: root.addChildren([search, item, home]),
    history: createMemoryHistory({ initialEntries: [path] }),
  });
  render(
    <ServicesProvider services={services(fetch, libraries)}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return router;
}

const sleep = (ms: number) =>
  new Promise((resolve) => {
    setTimeout(resolve, ms);
  });

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
  setSearchTerm('');
});

describe('Suche', () => {
  it('fragt erst nach der Pause und nur mit dem letzten Begriff', async () => {
    const requests: string[] = [];
    renderSearch((request) => {
      requests.push(new URL(request.url).searchParams.get('q') ?? '');
      return Promise.resolve(json({ items: [card('m1', 'The Matrix')], episodes: [], people: [] }));
    });
    const input = await screen.findByRole('searchbox', { name: 'Search' });
    expect(screen.getByText(/Type at least 2 characters/)).toBeTruthy();
    for (const value of ['m', 'ma', 'mat', 'matr']) {
      fireEvent.change(input, { target: { value } });
      await act(() => sleep(searchDelayMs / 5));
    }
    expect(requests).toEqual([]);
    expect(await screen.findByRole('article', { name: 'The Matrix' })).toBeTruthy();
    expect(requests).toEqual(['matr']);
  });

  it('bricht die laufende Abfrage ab, wenn sich der Begriff ändert', async () => {
    const signals = new Map<string, AbortSignal>();
    renderSearch((request) => {
      const q = new URL(request.url).searchParams.get('q') ?? '';
      signals.set(q, request.signal);
      if (q === 'slow')
        return new Promise<Response>((_, reject) => {
          request.signal.addEventListener('abort', () => {
            reject(new DOMException('aborted', 'AbortError'));
          });
        });
      return Promise.resolve(json({ items: [card('f1', 'Fast')], episodes: [], people: [] }));
    });
    const input = await screen.findByRole('searchbox', { name: 'Search' });
    fireEvent.change(input, { target: { value: 'slow' } });
    await waitFor(() => {
      expect(signals.has('slow')).toBe(true);
    });
    fireEvent.change(input, { target: { value: 'fast' } });
    expect(await screen.findByRole('article', { name: 'Fast' })).toBeTruthy();
    expect(signals.get('slow')?.aborted).toBe(true);
    expect(signals.get('fast')?.aborted).toBe(false);
  });

  it('zeigt bei 429 einen Hinweis statt eines Fehlers und „keine Treffer“ mit Text', async () => {
    renderSearch((request) =>
      Promise.resolve(
        new URL(request.url).searchParams.get('q') === 'busy'
          ? json({ status: 429, code: 'request.rate_limited' }, 429)
          : json({ items: [], episodes: [], people: [] }),
      ),
    );
    const input = await screen.findByRole('searchbox', { name: 'Search' });
    fireEvent.change(input, { target: { value: 'busy' } });
    expect(await screen.findByText('Searching too fast. Results follow in a moment.')).toBeTruthy();
    expect(screen.queryByRole('alert')).toBeNull();
    fireEvent.change(input, { target: { value: 'nothing' } });
    expect(await screen.findByText('No results for “nothing”.')).toBeTruthy();
  });

  it('übernimmt ?q=, Pfeile wandern durch die Treffer, Enter im Feld öffnet den ersten', async () => {
    const router = renderSearch(() => Promise.resolve(json({ items: [card('a', 'Alpha'), card('b', 'Beta')], episodes: [], people: [] })), '/search?q=al');
    const input = await screen.findByRole('searchbox', { name: 'Search' });
    await waitFor(() => {
      expect((input as HTMLInputElement).value).toBe('al');
    });
    await screen.findByRole('article', { name: 'Beta' });
    const links = screen.getAllByRole('link');
    fireEvent.keyDown(input, { key: 'ArrowDown' });
    expect(document.activeElement).toBe(links[0]);
    fireEvent.keyDown(links[0] as HTMLElement, { key: 'ArrowDown' });
    expect(document.activeElement).toBe(links[1]);
    fireEvent.keyDown(links[1] as HTMLElement, { key: 'ArrowDown' });
    expect(document.activeElement).toBe(links[1]);
    fireEvent.keyDown(links[1] as HTMLElement, { key: 'ArrowUp' });
    fireEvent.keyDown(links[0] as HTMLElement, { key: 'ArrowUp' });
    expect(document.activeElement).toBe(input);
    fireEvent.submit(input);
    await waitFor(() => {
      expect(router.state.location.pathname).toBe('/item/a');
    });
  });

  it('zeigt Personen, Filme und Serien, dann Folgen, nur Reihen mit Treffern, Pfeile beginnen bei den Personen (D124)', async () => {
    const episode = { ...card('e1', 'Pilot'), kind: 'episode' as const };
    renderSearch(
      () => Promise.resolve(json({ items: [card('m1', 'Drive')], episodes: [episode], people: [{ id: 'p1', name: 'Ryan Gosling', photoUrl: null, itemCount: 3 }] })),
      '/search?q=dr',
    );
    await screen.findByRole('article', { name: 'Pilot' });
    expect(screen.getAllByRole('heading', { level: 3 }).map((h) => h.textContent)).toEqual(['People', 'Movies and shows', 'Episodes']);
    expect(screen.getByRole('link', { name: 'Ryan Gosling 3 titles' }).getAttribute('href')).toBe('/person/p1');
    const input = screen.getByRole('searchbox', { name: 'Search' });
    fireEvent.keyDown(input, { key: 'ArrowDown' });
    expect(document.activeElement).toBe(screen.getByRole('link', { name: 'Ryan Gosling 3 titles' }));
    cleanup();
    setSearchTerm('');

    renderSearch(() => Promise.resolve(json({ items: [card('m1', 'Drive')], episodes: [], people: [] })), '/search?q=dr');
    await screen.findByRole('article', { name: 'Drive' });
    expect(screen.getAllByRole('heading', { level: 3 }).map((h) => h.textContent)).toEqual(['Movies and shows']);
  });

  it('leaves out the hits of a library this WebUI does not draw', async () => {
    const book = { ...card('b1', 'Dune'), libraryId: 'lib-b', kind: 'book' };
    renderSearch(
      () => Promise.resolve(json({ items: [card('m1', 'Drive'), book], episodes: [{ ...book, id: 'b2', title: 'Dune 2' }], people: [] })),
      '/search?q=du',
      [{ id: 'lib', name: 'Movies', type: 'movies', deletingAt: null }, { id: 'lib-b', name: 'Books', type: 'books', deletingAt: null }],
    );
    await screen.findByRole('article', { name: 'Drive' });
    await waitFor(() => {
      expect(screen.queryByRole('article', { name: 'Dune' })).toBeNull();
    });
    expect(screen.queryByRole('article', { name: 'Dune 2' })).toBeNull();
    expect(screen.getAllByRole('heading', { level: 3 }).map((h) => h.textContent)).toEqual(['Movies and shows']);
  });

  it('Taste / fokussiert das Suchfeld, Tippen auf einer anderen Seite führt zur Suche', async () => {
    const router = renderSearch(() => Promise.resolve(json({ items: [], episodes: [], people: [] })), '/');
    const input = await screen.findByRole('searchbox', { name: 'Search' });
    expect(input.id).toBe(searchInputId);
    fireEvent.keyDown(document.body, { key: '/' });
    expect(document.activeElement).toBe(input);
    fireEvent.change(input, { target: { value: 'x' } });
    await waitFor(() => {
      expect(router.state.location.pathname).toBe('/search');
    });
  });
});
