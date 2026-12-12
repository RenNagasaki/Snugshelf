import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { SurpriseBlock } from './SurpriseBlock';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const libraries = [
  { id: 'lib-m', name: 'Movies', type: 'movies', deletingAt: null },
  { id: 'lib-s', name: 'Shows', type: 'shows', deletingAt: null },
  { id: 'lib-c', name: 'Filler', type: 'clips', deletingAt: null },
  { id: 'lib-d', name: 'Leaving', type: 'movies', deletingAt: '2026-12-01T00:00:00Z' },
];

const card = (id: string) => ({
  id, libraryId: 'lib-m', kind: 'movie', title: id, year: null, indexNumber: null, parentIndexNumber: null, showId: null, showTitle: null, poster: null,
  userState: { watched: false, playCount: 0, favorite: false, watchlist: false, rating: null, lastPlayedAt: null, positionTicks: 0, unwatchedCount: null },
});

type Answer = () => Response;

function renderBlock(libraryId: string | undefined, surprise: Answer[]) {
  const calls: URLSearchParams[] = [];
  const facetCalls: (string | null)[] = [];
  const fetch = (request: Request) => {
    const url = new URL(request.url);
    switch (url.pathname) {
      case '/api/v1/libraries':
        return Promise.resolve(json(libraries));
      case '/api/v1/users/me':
        return Promise.resolve(json({ id: 'u1', name: 'anna' }));
      case '/api/v1/items/facets':
        facetCalls.push(url.searchParams.get('libraryId'));
        return Promise.resolve(json({ total: 2, genres: [{ value: 'Drama', count: 1 }, { value: 'Comedy', count: 1 }], years: [], tags: [], collections: [], letters: [] }));
      case '/api/v1/surprise': {
        calls.push(url.searchParams);
        const next = surprise.shift();
        return Promise.resolve(next === undefined ? json({}, 500) : next());
      }
      default:
        return Promise.resolve(json({}, 501));
    }
  };
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
  const root = createRootRoute({ component: Outlet });
  const home = createRoute({ getParentRoute: () => root, path: '/', component: () => <SurpriseBlock libraryId={libraryId} /> });
  const item = createRoute({ getParentRoute: () => root, path: '/item/$id', component: function Item() {
    return <p>{`item page ${item.useParams().id}`}</p>;
  } });
  const router = createRouter({ routeTree: root.addChildren([home, item]), history: createMemoryHistory({ initialEntries: ['/'] }) });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={client}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return { calls, facetCalls, router };
}

async function ready() {
  await screen.findByRole('option', { name: 'Drama' });
  await screen.findByText('Surprise me');
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
  localStorage.clear();
});

describe('SurpriseBlock on For you', () => {
  it('offers only selectable shelves and sends every chosen filter', async () => {
    const { calls } = renderBlock(undefined, [() => json(card('m7'))]);
    await ready();
    await screen.findByRole('option', { name: 'Movies' });
    const library = screen.getByLabelText('Shelf');
    expect([...library.querySelectorAll('option')].map((o) => o.textContent)).toEqual(['All shelves', 'Movies', 'Shows']);

    fireEvent.change(library, { target: { value: 'lib-s' } });
    await screen.findByRole('option', { name: 'Comedy' });
    fireEvent.change(screen.getByLabelText('Genre'), { target: { value: 'Comedy' } });
    fireEvent.change(screen.getByLabelText('Length'), { target: { value: '45' } });
    fireEvent.change(screen.getByLabelText('Age rating'), { target: { value: '12' } });
    fireEvent.change(screen.getByLabelText('Minimum rating'), { target: { value: '7' } });
    fireEvent.click(screen.getByLabelText('Only unwatched'));
    fireEvent.click(screen.getByRole('button', { name: 'Go' }));

    expect(await screen.findByText('item page m7')).toBeDefined();
    expect(Object.fromEntries(calls[0] ?? [])).toEqual({
      libraryId: 'lib-s', genre: 'Comedy', maxRuntime: '45', maxAgeRating: '12', unwatched: 'true', minRating: '7',
    });
  });

  it('says so inline when nothing fits and stays on the page', async () => {
    const { calls, router } = renderBlock(undefined, [() => new Response(null, { status: 204 })]);
    await ready();
    fireEvent.click(screen.getByRole('button', { name: 'Go' }));
    expect((await screen.findByRole('status')).textContent).toBe('Nothing on your shelves fits these filters.');
    expect(Object.fromEntries(calls[0] ?? [])).toEqual({});
    expect(router.state.location.pathname).toBe('/');

    fireEvent.change(screen.getByLabelText('Genre'), { target: { value: 'Drama' } });
    expect(screen.queryByRole('status')).toBeNull();
  });

  it('shows the server error', async () => {
    renderBlock(undefined, [() => json({ code: 'item.field_invalid', title: 'bad' }, 400)]);
    await ready();
    fireEvent.click(screen.getByRole('button', { name: 'Go' }));
    expect(await screen.findByRole('alert')).toBeDefined();
  });

  it('remembers the filters for the next visit and reads genres of the chosen shelf', async () => {
    const first = renderBlock(undefined, []);
    await ready();
    fireEvent.change(screen.getByLabelText('Shelf'), { target: { value: 'lib-m' } });
    fireEvent.change(screen.getByLabelText('Length'), { target: { value: '90' } });
    await waitFor(() => { expect(first.facetCalls).toContain('lib-m'); });
    cleanup();

    const again = renderBlock(undefined, [() => json(card('m1'))]);
    await ready();
    await waitFor(() => { expect(screen.getByLabelText<HTMLSelectElement>('Shelf').value).toBe('lib-m'); });
    expect(screen.getByLabelText<HTMLSelectElement>('Length').value).toBe('90');
    fireEvent.click(screen.getByRole('button', { name: 'Go' }));
    await screen.findByText('item page m1');
    expect(Object.fromEntries(again.calls[0] ?? [])).toEqual({ libraryId: 'lib-m', maxRuntime: '90' });
  });
});

describe('SurpriseBlock on a library Start tab', () => {
  it('has no shelf choice, always sends its library and keeps its own filters', async () => {
    localStorage.setItem('snugshelf-surprise-u1-home', JSON.stringify({ libraryId: 'lib-m', genre: 'Drama' }));
    const { calls, facetCalls } = renderBlock('lib-s', [() => json(card('s1'))]);
    await ready();
    expect(screen.queryByLabelText('Shelf')).toBeNull();
    expect(screen.getByLabelText<HTMLSelectElement>('Genre').value).toBe('');
    expect(facetCalls).toEqual(['lib-s']);
    fireEvent.click(screen.getByRole('button', { name: 'Go' }));
    await screen.findByText('item page s1');
    expect(Object.fromEntries(calls[0] ?? [])).toEqual({ libraryId: 'lib-s' });
  });
});
