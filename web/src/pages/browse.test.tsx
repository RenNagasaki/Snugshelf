import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { resetHomeSeed, setHomeSeedSource } from '../browse/homeSeed';
import { itemKeys } from '../ui/items';
import { BrowseHomePage } from './browse';
import { withLibraryTypes } from '../ui/testLibraryTypes';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function renderHome(libraries: unknown[] | Promise<unknown[]>, hubs: unknown[] = [], seeds: (string | null)[] = [], shelves?: unknown) {
  const fetch = (request: Request) => {
    const url = new URL(request.url);
    const path = url.pathname;
    if (path === '/api/v1/home') seeds.push(url.searchParams.get('seed'));
    if (path === '/api/v1/libraries') return Promise.resolve(libraries).then((l) => json(l));
    if (path === '/api/v1/users/me') return Promise.resolve(json({ id: 'u1', name: 'anna' }));
    if (path === '/api/v1/home') return Promise.resolve(json({ hubs }));
    if (path === '/api/v1/users/me/home-shelves' && shelves !== undefined) return Promise.resolve(json(shelves));
    return Promise.resolve(json({}, 501));
  };
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryTypes(fetch) }), events };
  const root = createRootRoute({ component: BrowseHomePage });
  const router = createRouter({ routeTree: root, history: createMemoryHistory({ initialEntries: ['/'] }) });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={client}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return client;
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
  localStorage.clear();
  resetHomeSeed();
});

describe('home page with clips libraries', () => {
  it('with only a clips library, says that no libraries are set up', async () => {
    renderHome([{ id: 'lib-c', name: 'Filler', type: 'clips', deletingAt: null }]);
    expect(await screen.findByText('No libraries set up yet.')).toBeDefined();
  });

  it('with a movies library, does not', async () => {
    const client = renderHome([
      { id: 'lib-c', name: 'Filler', type: 'clips', deletingAt: null },
      { id: 'lib-m', name: 'Movies', type: 'movies', deletingAt: null },
    ]);
    await waitFor(() => { expect(client.getQueryState(['libraries'])?.status).toBe('success'); });
    expect(await screen.findByText('Welcome, anna')).toBeDefined();
    expect(screen.queryByText('No libraries set up yet.')).toBeNull();
  });
});

const movie = (id: string, libraryId: string) => ({
  id,
  libraryId,
  kind: 'movie',
  title: id,
  year: null,
  indexNumber: null,
  parentIndexNumber: null,
  showId: null,
  showTitle: null,
  poster: null,
  userState: { watched: false, playCount: 0, favorite: false, watchlist: false, rating: null, lastPlayedAt: null, positionTicks: 0, unwatchedCount: null },
});

describe('home page while the libraries are still loading', () => {
  it('names no row like its section and shows the rows with their library names once loaded', async () => {
    let resolveLibraries: (libraries: unknown[]) => void = () => undefined;
    const libraries = new Promise<unknown[]>((resolve) => { resolveLibraries = resolve; });
    const client = renderHome(libraries, [
      { key: 'recently-added', libraryId: 'lib-m', items: [movie('m1', 'lib-m')] },
      { key: 'recently-added', libraryId: 'lib-s', items: [movie('m2', 'lib-s')] },
    ]);
    await waitFor(() => { expect(client.getQueryState(itemKeys.home())?.status).toBe('success'); });

    expect(screen.queryAllByRole('region')).toEqual([]);

    resolveLibraries([
      { id: 'lib-m', name: 'Movies', type: 'movies', deletingAt: null },
      { id: 'lib-s', name: 'Shows', type: 'shows', deletingAt: null },
    ]);
    expect(await screen.findByRole('region', { name: 'Movies' })).toBeDefined();
    expect(screen.getAllByRole('region').map((r) => r.querySelector('h2, h3')?.textContent)).toEqual(['Fresh on the shelf', 'Movies', 'Shows', 'Surprise me']);
  });

  it('drops the row of a library it cannot name', async () => {
    renderHome([{ id: 'lib-m', name: 'Movies', type: 'movies', deletingAt: null }], [
      { key: 'recently-added', libraryId: 'lib-m', items: [movie('m1', 'lib-m')] },
      { key: 'recently-added', libraryId: 'lib-gone', items: [movie('m2', 'lib-gone')] },
    ]);
    expect(await screen.findByRole('region', { name: 'Movies' })).toBeDefined();
    expect(screen.getAllByRole('region').map((r) => r.querySelector('h2, h3')?.textContent)).toEqual(['Fresh on the shelf', 'Movies', 'Surprise me']);
  });
});

describe('home carousel label (D152)', () => {
  const library = { id: 'lib-m', name: 'Movies', type: 'movies', deletingAt: null };

  it('follows the mode of the featured hub, with a me that has no homeCarousel', async () => {
    renderHome([library], [{ key: 'featured', libraryId: null, items: [movie('m1', 'lib-m')], mode: 'random' }]);
    expect(await screen.findByRole('region', { name: 'Picked from your shelf' })).toBeDefined();
    expect(screen.queryByRole('region', { name: 'New on your shelf' })).toBeNull();
  });

  it('keeps the newest label when the hub carries newest or no mode', async () => {
    renderHome([library], [{ key: 'featured', libraryId: null, items: [movie('m1', 'lib-m')], mode: 'newest' }]);
    expect(await screen.findByRole('region', { name: 'New on your shelf' })).toBeDefined();
    cleanup();
    renderHome([library], [{ key: 'featured', libraryId: null, items: [movie('m1', 'lib-m')] }]);
    expect(await screen.findByRole('region', { name: 'New on your shelf' })).toBeDefined();
  });
});

describe('home carousel reshuffle (D152)', () => {
  const library = { id: 'lib-m', name: 'Movies', type: 'movies', deletingAt: null };

  it('refetches /home with a new seed and shows slide 1 again, also when the answer is unchanged', async () => {
    const draws = [11, 22];
    setHomeSeedSource(() => draws.shift() ?? 0);
    const seeds: (string | null)[] = [];
    const items = [movie('m1', 'lib-m'), movie('m2', 'lib-m'), movie('m3', 'lib-m')];
    renderHome([library], [{ key: 'featured', libraryId: null, items, mode: 'random' }], seeds);
    expect(await screen.findByRole('link', { name: 'View m1' })).toBeDefined();
    fireEvent.click(screen.getByRole('button', { name: '3 of 3' }));
    expect(screen.getByRole('link', { name: 'View m3' })).toBeDefined();

    fireEvent.click(screen.getByRole('button', { name: 'Shuffle again' }));
    await waitFor(() => {
      expect(seeds).toEqual(['11', '22']);
    });
    expect(screen.getByRole('link', { name: 'View m1' }).getAttribute('href')).toBe('/item/m1');
    expect(screen.getByRole('button', { name: '1 of 3' }).getAttribute('aria-current')).toBe('true');
  });
});

describe('home order from the own shelves', () => {
  const library = { id: 'lib-m', name: 'Movies', type: 'movies', deletingAt: null };
  const hubs = [
    { key: 'recently-added', libraryId: 'lib-m', items: [movie('m1', 'lib-m')] },
    { key: 'next-up', libraryId: null, items: [movie('m2', 'lib-m')] },
    { key: 'watchlist', libraryId: null, items: [movie('m3', 'lib-m')] },
    { key: 'unwatched', libraryId: null, items: [movie('m4', 'lib-m')] },
    { key: 'soon-deleted', libraryId: null, items: [movie('m5', 'lib-m')] },
  ];
  const headings = () => screen.getAllByRole('region').map((r) => r.querySelector('h2, h3')?.textContent);

  it('orders hubs and blocks by the stored list, leaves out switched-off ones and puts unknown hubs last', async () => {
    const shelves = {
      stored: true,
      shelves: [
        { key: 'watchlist', on: true },
        { key: 'app:queue', on: true },
        { key: 'surprise', on: true },
        { key: 'next-up', on: false },
        { key: 'recently-added', on: true },
        { key: 'soon-deleted', on: true },
      ],
    };
    renderHome([library], hubs, [], shelves);

    expect(await screen.findByRole('region', { name: 'To-watch shelf' })).toBeDefined();
    expect(headings()).toEqual(['To-watch shelf', 'Surprise me', 'Fresh on the shelf', 'Movies', 'Up for deletion', 'Unwatched']);
  });

  it('without a stored list shows the default order', async () => {
    renderHome([library], hubs, [], { stored: false, shelves: [] });

    expect(await screen.findByRole('region', { name: 'Next up' })).toBeDefined();
    expect(headings()).toEqual(['Fresh on the shelf', 'Movies', 'Surprise me', 'Next up', 'To-watch shelf', 'Up for deletion', 'Unwatched']);
  });
});
