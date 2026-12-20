import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../../api/client';
import { ServicesProvider, type AppServices } from '../../app/context';
import type { AuthSession } from '../../auth/session';
import { LibraryGrid } from '../../browse/LibraryGrid';
import { parseGridSearch } from '../../browse/gridState';
import type { EventHub } from '../../events/eventHub';
import { initI18n } from '../../i18n';
import { ItemPage } from '../../pages/item';
import { collectSlots, ItemSlotsContext, type CollectedSlots, type ItemSlotProps } from '../slots';
import { formatRuntime } from './format';
import { withLibraryTypes } from '../../ui/testLibraryTypes';

const userState = { watched: false, playCount: 0, favorite: false, rating: null, lastPlayedAt: null, positionTicks: 0, unwatchedCount: null };

function detail(over: Record<string, unknown>) {
  return {
    id: 'x', libraryId: 'lib', parentId: null, kind: 'movie', title: 'X', sortTitle: 'X', originalTitle: null, year: null, indexNumber: null,
    parentIndexNumber: null, addedAt: '2026-01-01T00:00:00Z', addedAtSource: null, updatedAt: '2026-01-01T00:00:00Z', releaseDate: null,
    summary: null, rating: null, contentRating: null, ageRating: null, effectiveAgeRating: null, runtimeSeconds: null, removedAt: null,
    reactivatedAt: null, externalIds: {}, catalogueId: null, genres: [], tags: [], collections: [], credits: [], images: [], versions: [], userState,
    lockedFields: null, episodeOrdering: null, version: 1, ...over,
  };
}

function card(over: Record<string, unknown>) {
  return {
    id: 'c', libraryId: 'lib', kind: 'episode', title: 'C', year: null, indexNumber: null, parentIndexNumber: null, showId: null, showTitle: null,
    poster: null, userState, ...over,
  };
}

const json = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }));

/** A route that answers with a problem body and its status. */
class Problem {
  constructor(readonly status: number, readonly body: Record<string, unknown>) {}
}

const playTarget = (over: Record<string, unknown>) => ({
  itemId: 'x', seasonId: null, seasonNumber: null, episodeNumber: null, resume: false, positionTicks: 0, runtimeSeconds: null, openSeasonId: null, ...over,
});

function services(routes: Record<string, unknown>, requests: string[] = []): AppServices {
  const fetch = (request: Request) => {
    const url = new URL(request.url);
    requests.push(url.pathname + url.search);
    const body = routes[url.pathname];
    if (body instanceof Problem) return json(body.body, body.status);
    return body === undefined ? json({ code: 'item.not_found', status: 404, title: 'x' }, 404) : json(body);
  };
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  return { baseUrl: '/base', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryTypes(fetch) }), events };
}

function renderAt(path: string, app: AppServices, slots: CollectedSlots = collectSlots([])) {
  const root = createRootRoute({
    component: () => (
      <ItemSlotsContext.Provider value={slots}>
        <Outlet />
      </ItemSlotsContext.Provider>
    ),
  });
  const itemRoute = createRoute({
    getParentRoute: () => root,
    path: '/item/$id',
    component: function R() {
      const { id } = itemRoute.useParams();
      return <ItemPage key={id} id={id} />;
    },
  });
  const libraryRoute = createRoute({
    getParentRoute: () => root,
    path: '/library/$id',
    validateSearch: parseGridSearch,
    component: function L() {
      const { id } = libraryRoute.useParams();
      return <LibraryGrid libraryId={id} search={libraryRoute.useSearch()} />;
    },
  });
  const searchRoute = createRoute({ getParentRoute: () => root, path: '/search', component: () => <h2>Search page</h2> });
  const router = createRouter({ routeTree: root.addChildren([itemRoute, libraryRoute, searchRoute]), history: createMemoryHistory({ initialEntries: [path] }) });
  render(
    <ServicesProvider services={app}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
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

describe('Detailseite', () => {
  it('zeigt einen Film mit Eckdaten, Besetzung und Versionen', async () => {
    renderAt('/item/m', services({
      '/api/v1/items/m': detail({
        id: 'm', title: 'Big Buck Bunny', year: 2008, runtimeSeconds: 6000, contentRating: 'PG', rating: 72, genres: ['Animation'],
        summary: 'A rabbit.', credits: [{ name: 'Bunny', kind: 'actor', role: 'Himself', personId: 'p1', photoUrl: null }, { name: 'Sacha', kind: 'director', role: null, personId: 'p2', photoUrl: null }],
        versions: [{ id: 'v1', name: null, width: 3840, height: 2160, videoRange: 'HDR10' }],
      }),
    }));
    expect(await screen.findByRole('heading', { name: 'Big Buck Bunny' })).toBeDefined();
    expect(screen.getByText('1 h 40 min')).toBeDefined();
    expect(screen.getByText('72 / 100')).toBeDefined();
    expect(screen.getByRole('link', { name: 'Bunny Himself' }).getAttribute('href')).toBe('/person/p1');
    expect([...screen.getByRole('list', { name: 'Crew' }).querySelectorAll('li')].map((li) => li.textContent)).toEqual(['Sacha (Director)']);
    expect(screen.getByRole('link', { name: 'Sacha' }).getAttribute('href')).toBe('/person/p2');
    const versions = screen.getByRole('table');
    expect(within(versions).getByText('3840×2160')).toBeDefined();
    expect(within(versions).getByText('HDR10')).toBeDefined();
    expect(screen.queryByRole('navigation', { name: 'Breadcrumbs' })).toBeNull();
  });

  it('Film: Art als Zeile über dem Titel, opened directly "Back" goes to its shelf', async () => {
    renderAt('/item/m', services({ '/api/v1/items/m': detail({ id: 'm', title: 'Big Buck Bunny', libraryId: 'lib-2' }) }));
    const back = await screen.findByRole('link', { name: 'Back' });
    expect(back.getAttribute('href')).toBe('/library/lib-2');
    expect(screen.getByText('Movie').className).toBe('eyebrow');
  });

  it('opened from the search, "Back" returns to the search with its query', async () => {
    const router = renderAt('/search?q=bunny', services({ '/api/v1/items/m': detail({ id: 'm', title: 'Big Buck Bunny', libraryId: 'lib-2' }) }));
    expect(await screen.findByRole('heading', { name: 'Search page' })).toBeDefined();
    await router.navigate({ to: '/item/$id', params: { id: 'm' } });
    fireEvent.click(await screen.findByRole('link', { name: 'Back' }));
    expect(await screen.findByRole('heading', { name: 'Search page' })).toBeDefined();
    expect(router.state.location.href).toBe('/search?q=bunny');
  });

  it('a movie with a catalogue id shows trailers, gallery and the TMDB rating from its extras, and the slots get item and title', async () => {
    const seen: ItemSlotProps[] = [];
    const Probe = (props: ItemSlotProps) => {
      seen.push(props);
      return <p>probe {props.title.catalogueId}</p>;
    };
    const requests: string[] = [];
    renderAt(
      '/item/m',
      services({
        '/api/v1/items/m': detail({ id: 'm', title: 'Big Buck Bunny', rating: 72, externalIds: { tmdb: '10378' }, catalogueId: 'tmdb:10378' }),
        '/api/v1/items/m/extras': {
          trailers: [{ key: 'trailer-de1', name: 'Deutscher Trailer', type: 'Trailer', language: 'de' }],
          gallery: [{ kind: 'backdrop', thumbUrl: 'api/v1/images/tmdb/b1.jpg?st=1&size=w300', url: 'api/v1/images/tmdb/b1.jpg?st=1&size=w1280', width: 1920, height: 1080 }],
          rating: 64,
          voteCount: 1234,
        },
        '/api/v1/playback/presentation': { backdropEnabled: true, themeMusicEnabled: false, themeVolume: 0, trailerEmbedEnabled: false },
      }, requests),
      collectSlots([{ actions: [{ order: 10, Component: Probe }], panels: [{ order: 10, Component: Probe }], banner: [{ order: 10, Component: Probe }] }]),
    );
    expect(await screen.findByRole('link', { name: 'Watch Deutscher Trailer (Trailer) on YouTube' })).toBeDefined();
    const rating = screen.getByText('TMDB rating', { selector: 'dt' }).nextElementSibling?.textContent;
    expect(rating).toBe('6.4 (1,234 votes)');
    expect(screen.queryByText('72 / 100')).toBeNull();
    expect(screen.getByRole('button', { name: 'Open image 1 of 1' })).toBeDefined();
    expect(screen.getAllByText('probe tmdb:10378')).toHaveLength(3);
    const last = seen.at(-1);
    expect([last?.item?.id, last?.title.kind, last?.title.itemId, last?.title.name]).toEqual(['m', 'movie', 'm', 'Big Buck Bunny']);
    expect(requests.filter((r) => r.startsWith('/api/v1/items/m/extras'))).toEqual(['/api/v1/items/m/extras']);
  });

  it('without a catalogue id no extras are asked for; failing extras keep the page with the own rating', async () => {
    const requests: string[] = [];
    renderAt('/item/a', services({ '/api/v1/items/a': detail({ id: 'a', title: 'Home video', rating: 50 }) }, requests));
    expect(await screen.findByText('50 / 100')).toBeDefined();
    expect(requests.filter((r) => r.includes('/extras'))).toEqual([]);
    cleanup();

    renderAt('/item/b', services({ '/api/v1/items/b': detail({ id: 'b', title: 'Broken extras', rating: 61, externalIds: { tmdb: '1' }, catalogueId: 'tmdb:1' }) }));
    expect(await screen.findByRole('heading', { name: 'Broken extras' })).toBeDefined();
    expect(await screen.findByText('61 / 100')).toBeDefined();
    expect(screen.queryByRole('region', { name: 'Trailers' })).toBeNull();
  });

  it('Folge: kein Rücklink aufs Regal und keine Abfrage ihrer Bibliothek', async () => {
    const requests: string[] = [];
    renderAt('/item/e', services({ '/api/v1/items/e': detail({ id: 'e', kind: 'episode', title: 'Pilot', parentId: null }) }, requests));
    expect(await screen.findByRole('heading', { name: 'Pilot' })).toBeDefined();
    expect(screen.getByText('Episode').className).toBe('eyebrow');
    // Only the list, for the check whether this WebUI draws the item's library (m8-ext decision 7).
    expect(requests.filter((r) => r.startsWith('/api/v1/libraries'))).toEqual(['/api/v1/libraries']);
  });

  it('an item of a library of a type this WebUI does not draw shows the app hint instead of the page', async () => {
    renderAt('/item/b', services({
      '/api/v1/items/b': detail({ id: 'b', libraryId: 'lib-b', kind: 'book', title: 'Dune' }),
      '/api/v1/libraries': [{ id: 'lib-b', name: 'Books', type: 'books', deletingAt: null }],
    }));
    expect(await screen.findByText('This title is only available in an app.')).toBeDefined();
    expect(screen.getByRole('heading', { name: 'Dune' })).toBeDefined();
    expect(screen.queryByRole('button', { name: /Play/ })).toBeNull();
  });

  it('Serie: Staffel per Auswahlliste, Episodenliste mit Gesehen-Marke', async () => {
    renderAt('/item/s', services({
      '/api/v1/items/s': detail({ id: 's', kind: 'show', title: 'Dark' }),
      '/api/v1/items/s/children': [card({ id: 's1', kind: 'season', title: 'Season 1', indexNumber: 1 }), card({ id: 's2', kind: 'season', title: '', indexNumber: 2 })],
      '/api/v1/items/s1/children': [card({ id: 'e1', title: 'Secrets', indexNumber: 1, runtimeSeconds: 3000, userState: { ...userState, watched: true } })],
      '/api/v1/items/s2/children': [card({ id: 'e2', title: 'Lies', indexNumber: 1 })],
    }));
    const select = await screen.findByRole<HTMLSelectElement>('combobox', { name: 'Season' });
    expect(Array.from(select.options).map((o) => o.textContent)).toEqual(['Season 1', 'Season 2']);
    expect(select.value).toBe('s1');
    expect(await screen.findByRole('link', { name: /Secrets/ })).toBeDefined();
    expect(screen.getByText('50 min')).toBeDefined();
    expect(screen.getAllByText('Watched').length).toBeGreaterThan(0);
    expect(screen.queryByRole('link', { name: /^Open / })).toBeNull();

    fireEvent.change(select, { target: { value: 's2' } });
    expect(await screen.findByRole('link', { name: /Lies/ })).toBeDefined();
    expect(screen.queryByRole('link', { name: /Secrets/ })).toBeNull();
  });

  const seasons = {
    '/api/v1/items/s': detail({ id: 's', kind: 'show', title: 'Dark' }),
    '/api/v1/items/s/children': [
      card({ id: 's1', kind: 'season', title: 'Season 1', indexNumber: 1 }),
      card({ id: 's2', kind: 'season', title: 'Season 2', indexNumber: 2 }),
      card({ id: 's3', kind: 'season', title: 'Season 3', indexNumber: 3 }),
    ],
    '/api/v1/items/s1/children': [card({ id: 'e1', title: 'Secrets', indexNumber: 1 })],
    '/api/v1/items/s2/children': [card({ id: 'e2', title: 'Lies', indexNumber: 1 })],
    '/api/v1/items/s3/children': [card({ id: 'e3', title: 'Paradise', indexNumber: 1 })],
  };

  it('show: opens the season of the play target, the poster shows its progress and "Season 2 – Episode 3"; the own choice wins', async () => {
    renderAt('/item/s', services({
      ...seasons,
      '/api/v1/items/s/play-target': playTarget({ itemId: 'e2', seasonId: 's2', seasonNumber: 2, episodeNumber: 3, resume: true, positionTicks: 6_000_000_000, runtimeSeconds: 1200, openSeasonId: 's2' }),
    }));
    const select = await screen.findByRole<HTMLSelectElement>('combobox', { name: 'Season' });
    expect(select.value).toBe('s2');
    expect(await screen.findByRole('link', { name: /Lies/ })).toBeDefined();
    const progress = await screen.findByRole('progressbar', { name: '50 % watched' });
    expect([progress.getAttribute('value'), progress.getAttribute('max'), progress.closest('.item-poster') !== null]).toEqual(['50', '100', true]);
    expect(screen.getByText('Season 2 – Episode 3').className).toBe('item-play-target');

    fireEvent.change(select, { target: { value: 's1' } });
    expect(await screen.findByRole('link', { name: /Secrets/ })).toBeDefined();
    expect(select.value).toBe('s1');
  });

  it('show with nothing to play: the season comes from the 409 body, no progress and no caption', async () => {
    renderAt('/item/s', services({
      ...seasons,
      '/api/v1/items/s/play-target': new Problem(409, { code: 'item.nothing_to_play', status: 409, title: 'x', openSeasonId: 's3' }),
    }));
    const select = await screen.findByRole<HTMLSelectElement>('combobox', { name: 'Season' });
    expect(select.value).toBe('s3');
    expect(await screen.findByRole('link', { name: /Paradise/ })).toBeDefined();
    expect(screen.queryByRole('progressbar')).toBeNull();
    expect(document.querySelector('.item-play-target')).toBeNull();
  });

  it('show: an open season id the list does not hold falls back to the first season', async () => {
    renderAt('/item/s', services({ ...seasons, '/api/v1/items/s/play-target': playTarget({ itemId: 'e9', openSeasonId: 'gone' }) }));
    expect((await screen.findByRole<HTMLSelectElement>('combobox', { name: 'Season' })).value).toBe('s1');
  });

  it('season: caption "Episode 4" without progress when the target does not resume; none when the number is missing', async () => {
    renderAt('/item/se', services({
      '/api/v1/items/se': detail({ id: 'se', kind: 'season', title: 'Season 1' }),
      '/api/v1/items/se/children': [],
      '/api/v1/items/se/play-target': playTarget({ itemId: 'e4', seasonId: 'se', seasonNumber: 1, episodeNumber: 4, resume: false, positionTicks: 0, runtimeSeconds: 1200 }),
    }));
    expect(await screen.findByText('Episode 4')).toBeDefined();
    expect(screen.queryByRole('progressbar')).toBeNull();
    cleanup();

    renderAt('/item/se', services({
      '/api/v1/items/se': detail({ id: 'se', kind: 'season', title: 'Season 1' }),
      '/api/v1/items/se/children': [],
      '/api/v1/items/se/play-target': playTarget({ itemId: 'e4', seasonId: 'se', seasonNumber: 1, episodeNumber: null, resume: true, positionTicks: 12_000_000_000, runtimeSeconds: 1200 }),
    }));
    expect((await screen.findByRole('progressbar', { name: '100 % watched' })).getAttribute('value')).toBe('100');
    expect(document.querySelector('.item-play-target')).toBeNull();
  });

  it('movie: progress of its own position at the poster, no caption', async () => {
    renderAt('/item/m', services({
      '/api/v1/items/m': detail({ id: 'm', title: 'Big Buck Bunny', images: [{ id: 'img-1', kind: 'poster', url: 'api/v1/images/p.jpg', blurHash: null }] }),
      '/api/v1/items/m/play-target': playTarget({ itemId: 'm', resume: true, positionTicks: 1_500_000_000, runtimeSeconds: 600 }),
    }));
    const progress = await screen.findByRole('progressbar', { name: '25 % watched' });
    expect(progress.closest('.item-poster')?.querySelector('img')).not.toBeNull();
    expect(document.querySelector('.item-play-target')).toBeNull();
  });

  it('Episode: Brotkrumen Serie → Staffel → Episode', async () => {
    renderAt('/item/e', services({
      '/api/v1/items/e': detail({ id: 'e', kind: 'episode', title: 'Secrets', parentId: 'se', indexNumber: 1, parentIndexNumber: 1 }),
      '/api/v1/items/se': detail({ id: 'se', kind: 'season', title: 'Season 1', parentId: 'sh' }),
      '/api/v1/items/sh': detail({ id: 'sh', kind: 'show', title: 'Dark' }),
    }));
    const crumbs = await screen.findByRole('navigation', { name: 'Breadcrumbs' });
    expect(await within(crumbs).findByRole('link', { name: 'Dark' })).toBeDefined();
    expect(within(crumbs).getByRole('link', { name: 'Season 1' })).toBeDefined();
    expect(within(crumbs).getByText('Secrets').getAttribute('aria-current')).toBe('page');
    expect(screen.getByText('S01E01')).toBeDefined();
  });
});

describe('Raster', () => {
  it('lädt Facetten und Karten mit den Filtern der URL, A–Z-Leiste springt per startAt', async () => {
    const requests: string[] = [];
    const router = renderAt('/library/lib?genre=Drama&sort=year&desc=true', services({
      '/api/v1/libraries/lib': { id: 'lib', name: 'Movies', type: 'movies', deletingAt: null },
      '/api/v1/items/facets': { total: 3, genres: [{ value: 'Drama', count: 3 }], years: [], letters: [{ value: 'A', count: 2 }, { value: 'B', count: 1 }] },
      '/api/v1/items': { items: [card({ id: 'a', kind: 'movie', title: 'Alpha' })], nextCursor: null },
    }, requests));
    expect(await screen.findByText('3 items')).toBeDefined();
    expect(requests).toContain('/api/v1/items/facets?libraryId=lib&kind=movie&genre=Drama');
    expect(requests.some((r) => r.startsWith('/api/v1/items?') && r.includes('sort=year') && r.includes('desc=true') && r.includes('kind=movie'))).toBe(true);
    const bar = screen.getByRole('navigation', { name: 'Jump to letter' });
    expect(within(bar).queryByRole('link', { name: /^C,/ })).toBeNull();
    const a = within(bar).getByRole('link', { name: 'A, 2 items' });
    fireEvent.click(a);
    await waitFor(() => {
      expect(router.state.location.search).toEqual({ genre: 'Drama', desc: true, startAt: 'A' });
    });
    await waitFor(() => {
      expect(within(bar).getByRole('link', { name: 'A, 2 items' }).getAttribute('aria-current')).toBe('page');
    });
    expect(screen.getByLabelText('Sort by')).toHaveProperty('value', 'title');

    // Filter schreiben die URL, die Zurück-Taste stellt den Zustand her.
    fireEvent.change(screen.getByLabelText('Watched'), { target: { value: 'false' } });
    expect(router.state.location.search).toEqual({ genre: 'Drama', desc: true, startAt: 'A', watched: false });
    router.history.back();
    await waitFor(() => {
      expect(router.state.location.search).toEqual({ genre: 'Drama', desc: true, startAt: 'A' });
    });
    await waitFor(() => {
      expect(within(bar).getByRole('link', { name: 'A, 2 items' }).getAttribute('aria-current')).toBe('page');
    });
  });

  it('formatiert Laufzeiten', async () => {
    const i18n = await initI18n(['en']);
    expect(formatRuntime(i18n.t, 59 * 60)).toBe('59 min');
    expect(formatRuntime(i18n.t, 3600)).toBe('1 h 0 min');
    expect(formatRuntime(i18n.t, null)).toBeNull();
    expect(formatRuntime(i18n.t, 0)).toBeNull();
  });
});
