import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider, useSearch } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import { parseGridSearch } from '../browse/gridState';
import { setHomeSeedSource } from '../browse/homeSeed';
import { libraryPlaceLists, type CatalogueList, type CatalogueProvider, type DiscoverListsView } from '../discover/catalogueLists';
import type { MetadataProviderView } from '../metadata/providers';
import { parseLibraryBrowseSearch } from '../discover/discover';
import { bookProvider, noLists, tmdbLists, tmdbProvider } from '../discover/testCatalogueLists';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { LibraryPage } from '../pages/browse';
import type { HomeView, ItemCard } from '../ui/items';
import type { LibraryInput, LibraryView } from '../ui/libraries';
import { withAnime } from './anime';
import { decades, genreTiles } from './genres';
import { LibraryBrowseTab } from './LibraryBrowseTab';
import { LibraryShelfTab } from './LibraryShelfTab';
import { LibraryGenresTab } from './LibraryGenresTab';
import { libraryRows } from './libraryHome';
import { hasLibraryBrowse, libraryTabs, tabKeyTarget } from './LibraryTabs';
import { allMetadataProviders, bookdbMetadataProvider, libraryTypesByName, withLibraryTypes } from '../ui/testLibraryTypes';

const types = libraryTypesByName();

type Hub = HomeView['hubs'][number];

const userState = { watched: false, playCount: 0, favorite: false, watchlist: false, rating: null, lastPlayedAt: null, positionTicks: 0, unwatchedCount: null };
const card = (id: string, title = `Title ${id}`): ItemCard => ({
  id, libraryId: 'lib', kind: 'movie', title, year: null, indexNumber: null, parentIndexNumber: null, showId: null, showTitle: null, poster: null, userState,
});
const hub = (key: string, ids: string[], libraryId: string | null = 'lib'): Hub => ({ key, libraryId, items: ids.map((id) => card(id)) });
const library = (over: Partial<LibraryView> = {}): LibraryView => ({
  id: 'lib', name: 'Cartoons', type: 'shows', ratingCountry: 'DE', scanSchedule: null, historyBaselineAt: null, folders: [], deletingAt: null,
  deleteJobId: null, settings: {}, arrKind: null, typeAvailable: true, ...over,
});

const json = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }));
const notFound = () => json({ code: 'not_found', message: 'none' }, 404);

function services(fetch: (request: Request) => Promise<Response>, providers: readonly MetadataProviderView[] = allMetadataProviders): AppServices {
  const state: AuthState = { status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  return { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryTypes(fetch, undefined, providers) }), events: { subscribe: () => () => undefined } as unknown as EventHub };
}

async function renderAt(
  fetch: (request: Request) => Promise<Response>,
  url: string,
  routes: Record<string, () => ReactNode>,
  providers: readonly MetadataProviderView[] = allMetadataProviders,
) {
  const root = createRootRoute({ component: () => <Outlet /> });
  const children = Object.entries(routes).map(([path, component]) =>
    createRoute({
      getParentRoute: () => root,
      path,
      component,
      ...(path === '/library/$id' || path === '/library/$id/shelf' ? { validateSearch: parseGridSearch } : {}),
      ...(path === '/library/$id/browse' ? { validateSearch: parseLibraryBrowseSearch } : {}),
    }),
  );
  const router = createRouter({ routeTree: root.addChildren(children), history: createMemoryHistory({ initialEntries: [url] }) });
  render(
    <ServicesProvider services={services(fetch, providers)}>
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

function BrowseTab() {
  const { list } = useSearch({ from: '/library/$id/browse' });
  return <LibraryBrowseTab id="lib" list={list} />;
}

const placeholder = (text: string) => function Placeholder() {
  return <p>{text}</p>;
};

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('libraryPlaceLists', () => {
  const labels = (providers: ReturnType<typeof libraryPlaceLists>) => providers.map((p) => [p.id, p.lists.map((l) => l.label)]);
  const anime = { Anime: true };
  const both = { providers: [tmdbProvider, bookProvider] };
  const of = (type: string, settings: Record<string, unknown> = {}, view: DiscoverListsView = tmdbLists, providers: readonly MetadataProviderView[] | undefined = allMetadataProviders) =>
    labels(libraryPlaceLists(view, { type, settings: settings as LibraryView['settings'] }, types.get(type), providers));

  it('gives a movie library the movie lists and a show library on-the-air and airing-today instead of now playing', () => {
    expect(of('movies')).toEqual([['tmdb', ['Trending', 'Popular', 'Top rated', 'In cinemas', 'Coming soon']]]);
    expect(of('shows')).toEqual([['tmdb', ['Trending', 'Popular', 'Top rated', 'On the air', 'Airing today', 'New soon']]]);
    expect(libraryPlaceLists(tmdbLists, library(), types.get('shows'), allMetadataProviders).flatMap((p) => p.lists.map((l) => l.group))).toEqual(Array<string>(6).fill('shows'));
  });

  it('gives an anime library the anime lists of its kind with the current season (library condition Anime = true)', () => {
    expect(of('shows', anime)).toEqual([['tmdb', ['Trending', 'Popular', 'Top rated', 'On the air', 'Airing today', 'New soon', 'Current season']]]);
    expect(of('movies', anime)).toEqual([['tmdb', ['Trending', 'Popular', 'Top rated', 'In cinemas', 'Coming soon', 'Current season']]]);
    expect(of('movies', { Anime: 'true' })[0]?.[1]).toHaveLength(5);
  });

  it('takes only catalogue providers of the library\'s effective metadata provider list (developer decision 2026-12-21)', () => {
    expect(of('shows', {}, both)).toEqual([['tmdb', ['Trending', 'Popular', 'Top rated', 'On the air', 'Airing today', 'New soon']]]);
    expect(of('shows', { MetadataProviders: ['nfo'] })).toEqual([]);
    expect(of('shows', { MetadataProviders: ['nfo', 'bookdb'] }, both)).toEqual([]);
    expect(of('clips')).toEqual([]);
    expect(of('books', {}, both)).toEqual([['bookdb', ['New books']]]);
    expect(of('books', { MetadataProviders: [] }, both)).toEqual([]);
    expect(libraryPlaceLists(tmdbLists, library(), types.get('shows'), undefined)).toEqual([]);
    expect(of('shows', {}, noLists)).toEqual([]);
  });

  it('filters by content kind only when the library type has one', () => {
    const movieBooks = { providers: [{ ...bookProvider, lists: [{ ...bookProvider.lists[0], contentKind: 'movie' } as CatalogueList] }] };
    expect(of('books', {}, movieBooks)).toEqual([['bookdb', ['New books']]]);
    const showdb: MetadataProviderView = { ...bookdbMetadataProvider, id: 'showdb', label: 'ShowDB', kinds: ['show'] };
    const showLists = { providers: [{ ...movieBooks.providers[0], id: 'showdb' } as CatalogueProvider] };
    expect(of('shows', { MetadataProviders: ['showdb'] }, showLists, [...allMetadataProviders, showdb])).toEqual([]);
  });
});

describe('parseLibraryBrowseSearch', () => {
  it('keeps a provider id and a list key of the right form, drops other values and keys', () => {
    expect(parseLibraryBrowseSearch({ provider: 'tmdb', list: 'shows.airing-today.series' })).toEqual({ provider: 'tmdb', list: 'shows.airing-today.series' });
    expect(parseLibraryBrowseSearch({ list: 'nowPlaying', genre: 'Drama' })).toEqual({ list: 'nowPlaying' });
    expect(parseLibraryBrowseSearch({ provider: 'Tmdb', list: 'onTheAir ' })).toEqual({});
    expect(parseLibraryBrowseSearch({ list: 3 })).toEqual({});
    expect(parseLibraryBrowseSearch({})).toEqual({});
  });
});


describe('libraryRows', () => {
  const hubs = [hub('watchlist', ['w']), hub('unwatched', ['u']), hub('next-up', ['n']), hub('soon-deleted', ['s']), hub('recently-added', ['r']), hub('soon-deleted', [])];

  it('orders next up, soon deleted, unwatched and drops the watchlist, empty hubs and the blocks', () => {
    expect(libraryRows(hubs, true).map((h) => h.key)).toEqual(['next-up', 'soon-deleted', 'unwatched']);
  });

  it('has no next up row in a library of a type without series', () => {
    expect(libraryRows(hubs, false).map((h) => h.key)).toEqual(['soon-deleted', 'unwatched']);
  });
});

describe('genres and decades', () => {
  it('sorts genres by count then name and drops empty ones', () => {
    expect(genreTiles([{ value: 'Drama', count: 2 }, { value: 'Action', count: '2' }, { value: 'Zombie', count: 5 }, { value: 'Empty', count: 0 }], 'en')).toEqual([
      { name: 'Zombie', count: 5 }, { name: 'Action', count: 2 }, { name: 'Drama', count: 2 },
    ]);
  });

  it('sums years per decade, oldest first, and skips years that are no number', () => {
    expect(decades([{ value: '1999', count: 1 }, { value: '1990', count: '2' }, { value: '2000', count: 4 }, { value: 'unknown', count: 3 }, { value: '1985', count: 0 }])).toEqual([
      { from: 1990, to: 1999, count: 3 }, { from: 2000, to: 2009, count: 4 },
    ]);
    expect(decades([])).toEqual([]);
  });
});

describe('withAnime', () => {
  const body = (over: Partial<LibraryInput> = {}): LibraryInput => ({ name: 'A', type: 'shows', folders: [], ratingCountry: null, scanSchedule: null, settings: null, ...over });

  it('keeps settings unchanged while the switch did not change', () => {
    expect(withAnime(body(), library({ settings: {} }), false, types.get('shows')).settings).toBeNull();
    expect(withAnime(body(), library({ settings: { Anime: true } as unknown as LibraryView['settings'] }), true, types.get('shows')).settings).toBeNull();
  });

  it('adds Anime to the other settings and removes it again', () => {
    const before = library({ settings: { Language: 'de-DE' } as unknown as LibraryView['settings'] });
    expect(withAnime(body(), before, true, types.get('shows')).settings).toEqual({ Language: 'de-DE', Anime: true });
    const on = library({ settings: { Language: 'de-DE', Anime: true } as unknown as LibraryView['settings'] });
    expect(withAnime(body(), on, false, types.get('shows')).settings).toEqual({ Language: 'de-DE' });
    expect(withAnime(body({ settings: { EpisodeOrdering: 'dvd' } as unknown as NonNullable<LibraryInput['settings']> }), on, false, types.get('shows')).settings).toEqual({ EpisodeOrdering: 'dvd' });
  });

  it('never sends Anime for clips or an addon type, even when the checkbox state is on', () => {
    expect(withAnime(body({ type: 'clips' }), undefined, true, types.get('clips')).settings).toBeNull();
    expect(withAnime(body({ type: 'books' }), undefined, true, types.get('books')).settings).toBeNull();
    expect(withAnime(body({ type: 'movies' }), undefined, true, types.get('movies')).settings).toEqual({ Anime: true });
  });
});

describe('tab bar', () => {
  it('has Stoebern while libraryPlaceLists has a list; while loading when the library lists a provider', () => {
    expect(libraryTabs(true)).toEqual(['start', 'browse', 'shelf', 'collections', 'genres']);
    expect(libraryTabs(false)).toEqual(['start', 'shelf', 'collections', 'genres']);
    const has = (view: DiscoverListsView | undefined, type: string, settings: Record<string, unknown> = {}, providers: readonly MetadataProviderView[] | undefined = allMetadataProviders) =>
      hasLibraryBrowse(view, { type, settings: settings as LibraryView['settings'] }, types.get(type), providers);
    expect(has(tmdbLists, 'shows')).toBe(true);
    expect(has(tmdbLists, 'movies', { Anime: true })).toBe(true);
    expect(has(tmdbLists, 'youtube')).toBe(false);
    expect(has(noLists, 'shows')).toBe(false);
    expect(has({ providers: [bookProvider] }, 'movies')).toBe(false);
    expect(has({ providers: [bookProvider] }, 'books')).toBe(true);
    expect(has(tmdbLists, 'shows', { MetadataProviders: ['nfo'] })).toBe(false);
    expect(has(undefined, 'shows')).toBe(true);
    expect(hasLibraryBrowse(tmdbLists, { type: 'books', settings: {} }, types.get('books'), undefined)).toBe(true);
    expect(has(undefined, 'clips')).toBe(false);
    expect(has(undefined, 'shows', { MetadataProviders: [] })).toBe(false);
    expect(hasLibraryBrowse(undefined, { type: 'shows', settings: {} }, undefined, undefined)).toBe(false);
  });

  it('moves with arrows around, Home and End, other keys do nothing', () => {
    expect(tabKeyTarget('ArrowRight', 4, 5)).toBe(0);
    expect(tabKeyTarget('ArrowLeft', 0, 5)).toBe(4);
    expect(tabKeyTarget('Home', 3, 5)).toBe(0);
    expect(tabKeyTarget('End', 0, 5)).toBe(4);
    expect(tabKeyTarget('Enter', 0, 5)).toBeNull();
    expect(tabKeyTarget('ArrowRight', 0, 0)).toBeNull();
  });
});

describe('library tabs', () => {
  const requests: URL[] = [];
  const fetchWith = (lib: LibraryView, extra: (url: URL) => Promise<Response> | null = () => null, lists: DiscoverListsView = tmdbLists) => (request: Request) => {
    const url = new URL(request.url);
    requests.push(url);
    if (url.pathname === `/api/v1/libraries/${lib.id}`) return json(lib);
    if (url.pathname === '/api/v1/discover/lists') return json(lists);
    return extra(url) ?? notFound();
  };

  afterEach(() => {
    requests.length = 0;
  });

  it('a library of a type this WebUI does not draw shows the app hint instead of its tabs, and asks no hubs or items', async () => {
    await renderAt(fetchWith(library({ type: 'books', name: 'Comics' })), '/library/lib/shelf', { '/library/$id/shelf': () => <LibraryShelfTab id="lib" search={{}} /> });
    expect(await screen.findByText('This shelf is only available in an app.')).toBeDefined();
    expect(screen.getByRole('heading', { name: 'Comics' })).toBeDefined();
    expect(screen.queryByRole('navigation', { name: 'Sections of Comics' })).toBeNull();
    expect(requests.map((u) => u.pathname)).toEqual(['/api/v1/libraries/lib']);
  });

  it('marks the active tab from the URL and moves the focus with the arrow keys', async () => {
    await renderAt(fetchWith(library()), '/library/lib/genres', { '/library/$id/genres': () => <LibraryGenresTab id="lib" /> });

    const nav = await screen.findByRole('navigation', { name: 'Sections of Cartoons' });
    await within(nav).findByRole('link', { name: 'Browse' });
    const links = within(nav).getAllByRole('link');
    expect(links.map((a) => a.textContent)).toEqual(['Start', 'Browse', 'Shelf', 'Collections', 'Genres']);
    expect(links.map((a) => a.getAttribute('aria-current'))).toEqual([null, null, null, null, 'page']);
    expect(links.map((a) => a.getAttribute('href'))).toEqual(['/library/lib', '/library/lib/browse', '/library/lib/shelf', '/library/lib/collections', '/library/lib/genres']);
    links[4]?.focus();
    fireEvent.keyDown(links[4] as HTMLElement, { key: 'ArrowRight' });
    expect(document.activeElement).toBe(links[0]);
    fireEvent.keyDown(links[0] as HTMLElement, { key: 'End' });
    expect(document.activeElement).toBe(links[4]);
  });

  const hit = (url: URL) =>
    url.pathname === '/api/v1/discover' ? json({ page: 1, totalPages: 1, items: [{ kind: 'show', catalogueId: 'tmdb:7', title: `Hit ${url.searchParams.get('list') ?? ''}`, year: 2026, overview: null, posterUrl: null, rating: null, itemId: null, watchlist: false }] }) : null;
  const asked = () => requests.filter((u) => u.pathname === '/api/v1/discover').map((u) => [u.searchParams.get('provider'), u.searchParams.get('list')]);

  it('Stoebern of a show library asks the library lists of the shows group', async () => {
    const router = await renderAt(fetchWith(library(), hit), '/library/lib/browse', { '/library/$id/browse': BrowseTab });

    const group = await screen.findByRole('group', { name: 'List' });
    expect(within(group).getAllByRole('button').map((b) => b.textContent)).toEqual(['Trending', 'Popular', 'Top rated', 'On the air', 'Airing today', 'New soon']);
    expect(screen.queryByRole('group', { name: 'Source' })).toBeNull();
    await screen.findAllByText('Hit shows.trending.series');
    fireEvent.click(within(group).getByRole('button', { name: 'Airing today' }));
    await screen.findAllByText('Hit shows.airing-today.series');
    expect(router.state.location.href).toBe('/library/lib/browse?provider=tmdb&list=shows.airing-today.series');
    expect(within(group).getByRole('button', { name: 'Airing today' }).getAttribute('aria-pressed')).toBe('true');
    expect(asked()).toEqual([['tmdb', 'shows.trending.series'], ['tmdb', 'shows.airing-today.series']]);
    expect(requests.some((u) => u.searchParams.has('category'))).toBe(false);

    fireEvent.click(within(group).getByRole('button', { name: 'Trending' }));
    await waitFor(() => {
      expect(router.state.location.href).toBe('/library/lib/browse');
    });
  });

  it('Stoebern opens the list named in the URL, maps an old ?list= link and falls back from a list the library lacks', async () => {
    await renderAt(fetchWith(library(), hit), '/library/lib/browse?provider=tmdb&list=shows.on-the-air.series', { '/library/$id/browse': BrowseTab });
    await screen.findAllByText('Hit shows.on-the-air.series');
    expect(within(screen.getByRole('group', { name: 'List' })).getByRole('button', { name: 'On the air' }).getAttribute('aria-pressed')).toBe('true');
    cleanup();

    const old = await renderAt(fetchWith(library(), hit), '/library/lib/browse?list=onTheAir', { '/library/$id/browse': BrowseTab });
    await waitFor(() => {
      expect(old.state.location.href).toBe('/library/lib/browse?provider=tmdb&list=shows.on-the-air.series');
    });
    cleanup();
    requests.length = 0;

    const lacking = await renderAt(fetchWith(library(), hit), '/library/lib/browse?list=currentSeason', { '/library/$id/browse': BrowseTab });
    await screen.findAllByText('Hit shows.trending.series');
    await waitFor(() => {
      expect(lacking.state.location.href).toBe('/library/lib/browse');
    });
    expect(asked()).toEqual([['tmdb', 'shows.trending.series']]);
  });

  it('Stoebern of an anime movie library offers the current season of the anime group', async () => {
    const lib = library({ type: 'movies', settings: { Anime: true } as unknown as LibraryView['settings'] });
    const fetch = fetchWith(lib, (url) => (url.pathname === '/api/v1/discover' ? json({ page: 1, totalPages: 1, items: [] }) : null));
    await renderAt(fetch, '/library/lib/browse', { '/library/$id/browse': BrowseTab });

    const group = await screen.findByRole('group', { name: 'List' });
    expect(await screen.findByText('Lists, titles and posters from TMDB.')).toBeTruthy();
    fireEvent.click(within(group).getByRole('button', { name: 'Current season' }));
    expect(await screen.findByText('Current season from AniList, titles and posters from TMDB.')).toBeTruthy();
    await waitFor(() => {
      expect(asked().at(-1)).toEqual(['tmdb', 'anime.current-season.movie']);
    });
  });

  it('Stoebern with two providers of the library list offers the provider choice; a provider\'s lists of several groups carry the group', async () => {
    const showdb: MetadataProviderView = { ...bookdbMetadataProvider, id: 'showdb', label: 'ShowDB', kinds: ['show'] };
    const mixed = {
      ...bookProvider,
      id: 'showdb',
      label: 'ShowDB',
      lists: [...bookProvider.lists, { ...bookProvider.lists[0], key: 'top-comics', label: 'Top', group: 'comics', groupLabel: 'Comics' } as CatalogueList],
    };
    const lib = library({ settings: { MetadataProviders: ['nfo', 'tmdb', 'showdb'] } as unknown as LibraryView['settings'] });
    const fetch = fetchWith(lib, hit, { providers: [tmdbProvider, mixed, bookProvider] });
    const router = await renderAt(fetch, '/library/lib/browse', { '/library/$id/browse': BrowseTab }, [...allMetadataProviders, showdb]);

    const source = await screen.findByRole('group', { name: 'Source' });
    expect(within(source).getAllByRole('button').map((b) => b.textContent)).toEqual(['TMDB', 'ShowDB']);
    fireEvent.click(within(source).getByRole('button', { name: 'ShowDB' }));
    await screen.findAllByText('Hit new-books');
    expect(router.state.location.href).toBe('/library/lib/browse?provider=showdb&list=new-books');
    expect(within(screen.getByRole('group', { name: 'List' })).getAllByRole('button').map((b) => b.textContent)).toEqual(['New books', 'Comics: Top']);
  });

  it('Stoebern of a library whose provider list has no catalogue provider sends to Start', async () => {
    const lib = library({ settings: { MetadataProviders: ['nfo'] } as unknown as LibraryView['settings'] });
    const router = await renderAt(fetchWith(lib, hit), '/library/lib/browse', {
      '/library/$id/browse': BrowseTab,
      '/library/$id': placeholder('Start tab'),
    });
    expect(await screen.findByText('Start tab')).toBeDefined();
    expect(router.state.location.href).toBe('/library/lib');
    expect(asked()).toEqual([]);
  });

  it('Stoebern without an active catalogue provider sends to Start, and the tab bar has no Stoebern', async () => {
    const router = await renderAt(fetchWith(library(), hit, noLists), '/library/lib/browse', {
      '/library/$id/browse': BrowseTab,
      '/library/$id': function Start() {
        return <LibraryGenresTab id="lib" />;
      },
    });
    await waitFor(() => {
      expect(router.state.location.href).toBe('/library/lib');
    });
    const nav = await screen.findByRole('navigation', { name: 'Sections of Cartoons' });
    await waitFor(() => {
      expect(within(nav).getAllByRole('link').map((a) => a.textContent)).toEqual(['Start', 'Shelf', 'Collections', 'Genres']);
    });
    expect(asked()).toEqual([]);
  });

  it('Regal names the library once and labels its grid as the shelf', async () => {
    const fetch = fetchWith(library({ type: 'movies' }), (url) =>
      url.pathname === '/api/v1/items/facets'
        ? json({ total: 0, genres: [], years: [], letters: [], tags: [], collections: [] })
        : url.pathname === '/api/v1/items'
          ? json({ items: [], nextCursor: null })
          : null,
    );
    await renderAt(fetch, '/library/lib/shelf', { '/library/$id/shelf': () => <LibraryShelfTab id="lib" search={{}} /> });

    expect(await screen.findByRole('region', { name: 'Shelf' })).toBeTruthy();
    expect(screen.getAllByRole('heading', { name: 'Cartoons' })).toHaveLength(1);
  });

  it('Genres links every genre tile and decade to the shelf with its filter', async () => {
    const fetch = fetchWith(library({ type: 'movies' }), (url) =>
      url.pathname === '/api/v1/items/facets'
        ? json({ total: 6, genres: [{ value: 'Sci-Fi', count: 1 }, { value: 'Drama', count: 4 }], years: [{ value: '1994', count: 2 }, { value: '2003', count: 4 }], letters: [], tags: [], collections: [] })
        : null,
    );
    await renderAt(fetch, '/library/lib/genres', { '/library/$id/genres': () => <LibraryGenresTab id="lib" /> });

    const tiles = within(await screen.findByRole('region', { name: 'Genres' })).getAllByRole('link');
    expect(tiles.map((a) => [a.textContent, a.getAttribute('href')])).toEqual([
      ['Drama4 titles', '/library/lib/shelf?genre=Drama'],
      ['Sci-Fi1 title', '/library/lib/shelf?genre=Sci-Fi'],
    ]);
    const line = within(screen.getByRole('region', { name: 'Decades' })).getAllByRole('link');
    expect(line.map((a) => [a.textContent, a.getAttribute('href')])).toEqual([
      ['1990s2 titles', '/library/lib/shelf?yearFrom=1990&yearTo=1999'],
      ['2000s4 titles', '/library/lib/shelf?yearFrom=2000&yearTo=2009'],
    ]);
    expect(requests.find((u) => u.pathname === '/api/v1/items/facets')?.searchParams.get('kind')).toBe('movie');
  });

  it('Start asks the hubs of the library and shows its rows without the watchlist', async () => {
    setHomeSeedSource(() => 42);
    const home: HomeView = {
      hubs: [hub('watchlist', ['w'], null), hub('recently-added', ['r']), hub('next-up', ['n']), hub('unwatched', ['u'])],
    };
    const fetch = fetchWith(library(), (url) => (url.pathname === '/api/v1/home' ? json(home) : null));
    await renderAt(fetch, '/library/lib', { '/library/$id': () => <LibraryPage id="lib" search={{}} /> });

    expect(await screen.findByRole('heading', { name: 'Unwatched' })).toBeTruthy();
    expect(screen.getByRole('heading', { name: 'Next up' })).toBeTruthy();
    expect(screen.getByRole('heading', { name: 'Fresh on the shelf' })).toBeTruthy();
    expect(screen.queryByText('Title w')).toBeNull();
    const asked = requests.find((u) => u.pathname === '/api/v1/home');
    expect([asked?.searchParams.get('libraryId'), asked?.searchParams.get('seed')]).toEqual(['lib', '42']);
  });

  it('an old library link with grid filters lands on the shelf with them', async () => {
    const second = await renderAt(fetchWith(library()), '/library/lib?genre=Drama', {
      '/library/$id': function Start() {
        return <LibraryPage id="lib" search={{ genre: 'Drama' }} />;
      },
      '/library/$id/shelf': placeholder('shelf'),
    });
    expect(await screen.findByText('shelf')).toBeTruthy();
    expect(second.state.location.href).toBe('/library/lib/shelf?genre=Drama');
  });
});
