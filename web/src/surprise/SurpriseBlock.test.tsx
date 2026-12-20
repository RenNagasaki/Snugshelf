import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { SurpriseBlock } from './SurpriseBlock';
import { withLibraryTypes } from '../ui/testLibraryTypes';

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
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryTypes(fetch) }), events };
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
  await screen.findByText('Surprise me');
}

async function openFilters() {
  fireEvent.click(screen.getByRole('button', { name: 'Choose filters' }));
  const popover = await screen.findByRole('dialog', { name: 'Surprise me filters' });
  await within(popover).findByRole('option', { name: 'Drama' });
  return popover;
}

function chipTexts() {
  const list = screen.queryByRole('list', { name: 'Active filters' });
  return list === null ? [] : [...list.querySelectorAll('li > span')].map((s) => s.textContent);
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
  localStorage.clear();
});

describe('SurpriseBlock on For you', () => {
  it('is a tile with title, hint, filter and dice button and keeps the filters closed until asked', async () => {
    const { facetCalls } = renderBlock(undefined, []);
    await ready();
    const region = screen.getByRole('region', { name: 'Surprise me' });
    expect(within(region).getByText('A random title from your shelves').className).toBe('surprise-hint');
    expect(within(region).getAllByRole('button').map((b) => b.getAttribute('aria-label'))).toEqual(['Choose filters', 'Go']);
    expect(screen.getByRole('button', { name: 'Choose filters' }).getAttribute('aria-expanded')).toBe('false');
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(screen.queryByRole('list', { name: 'Active filters' })).toBeNull();
    expect(facetCalls).toEqual([]);
  });

  it('offers only selectable shelves in the popover, shows every chosen filter as a chip and sends them', async () => {
    const { calls } = renderBlock(undefined, [() => json(card('m7'))]);
    await ready();
    const popover = await openFilters();
    const library = within(popover).getByLabelText('Shelf');
    expect([...library.querySelectorAll('option')].map((o) => o.textContent)).toEqual(['All shelves', 'Movies', 'Shows']);

    fireEvent.change(library, { target: { value: 'lib-s' } });
    await within(popover).findByRole('option', { name: 'Comedy' });
    fireEvent.change(within(popover).getByLabelText('Genre'), { target: { value: 'Comedy' } });
    fireEvent.change(within(popover).getByLabelText('Length'), { target: { value: '45' } });
    fireEvent.change(within(popover).getByLabelText('Age rating'), { target: { value: '12' } });
    fireEvent.change(within(popover).getByLabelText('Minimum rating'), { target: { value: '7' } });
    fireEvent.click(within(popover).getByLabelText('Only unwatched'));
    expect(chipTexts()).toEqual(['Shelf: Shows', 'Genre: Comedy', 'Length: up to 45 min', 'Age rating: up to 12', 'Minimum rating: 7 or more', 'Only unwatched']);

    fireEvent.click(screen.getByRole('button', { name: 'Go' }));
    expect(await screen.findByText('item page m7')).toBeDefined();
    expect(Object.fromEntries(calls[0] ?? [])).toEqual({
      libraryId: 'lib-s', genre: 'Comedy', maxRuntime: '45', maxAgeRating: '12', unwatched: 'true', minRating: '7',
    });
  });

  it('moves the focus into the popover; Escape closes it and gives the focus back', async () => {
    renderBlock(undefined, []);
    await ready();
    const toggle = screen.getByRole('button', { name: 'Choose filters' });
    const popover = await openFilters();
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    expect(toggle.getAttribute('aria-controls')).toBe(popover.id);
    expect(document.activeElement).toBe(within(popover).getByLabelText('Shelf'));

    fireEvent.keyDown(within(popover).getByLabelText('Genre'), { key: 'Escape' });
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(toggle);
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
  });

  it('closes on a click outside and gives the focus back, but not on a click inside', async () => {
    renderBlock(undefined, []);
    await ready();
    const toggle = screen.getByRole('button', { name: 'Choose filters' });
    const popover = await openFilters();
    fireEvent.click(within(popover).getByLabelText('Length'));
    expect(screen.getByRole('dialog')).toBe(popover);

    fireEvent.click(screen.getByText('A random title from your shelves'));
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(toggle);
  });

  it('treats the focus a click on text gives the page container as no choice, but keeps it on a control clicked outside', async () => {
    renderBlock(undefined, []);
    await ready();
    const toggle = screen.getByRole('button', { name: 'Choose filters' });
    const main = document.createElement('main');
    main.tabIndex = -1;
    const other = document.createElement('button');
    document.body.append(main, other);
    try {
      let popover = await openFilters();
      fireEvent.focusOut(within(popover).getByLabelText('Shelf'), { relatedTarget: main });
      main.focus();
      expect(screen.getByRole('dialog')).toBe(popover);
      fireEvent.click(main);
      expect(screen.queryByRole('dialog')).toBeNull();
      expect(document.activeElement).toBe(toggle);

      popover = await openFilters();
      other.focus();
      fireEvent.click(other);
      expect(screen.queryByRole('dialog')).toBeNull();
      expect(document.activeElement).toBe(other);
    } finally {
      main.remove();
      other.remove();
    }
  });

  it('closes when the focus tabs out of it and leaves the focus there', async () => {
    renderBlock(undefined, []);
    await ready();
    const popover = await openFilters();
    const go = screen.getByRole('button', { name: 'Go' });
    const outside = document.createElement('button');
    document.body.append(outside);
    fireEvent.focusOut(within(popover).getByLabelText('Only unwatched'), { relatedTarget: go });
    expect(screen.getByRole('dialog')).toBe(popover);
    fireEvent.focusOut(within(popover).getByLabelText('Only unwatched'), { relatedTarget: outside });
    expect(screen.queryByRole('dialog')).toBeNull();
    outside.remove();
  });

  it('takes a filter out with its chip: the stored filters and the next draw follow, the focus stays in the chips', async () => {
    localStorage.setItem('snugshelf-surprise-u1-home', JSON.stringify({ libraryId: 'lib-m', genre: 'Drama', maxRuntime: 90 }));
    const { calls } = renderBlock(undefined, [() => json(card('m3'))]);
    await ready();
    await waitFor(() => { expect(chipTexts()).toEqual(['Shelf: Movies', 'Genre: Drama', 'Length: up to 90 min']); });

    fireEvent.click(screen.getByRole('button', { name: 'Take Genre: Drama out of the filters' }));
    expect(chipTexts()).toEqual(['Shelf: Movies', 'Length: up to 90 min']);
    expect(JSON.parse(localStorage.getItem('snugshelf-surprise-u1-home') ?? 'null')).toEqual({ libraryId: 'lib-m', maxRuntime: 90 });
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Take Length: up to 90 min out of the filters' }));

    fireEvent.click(screen.getByRole('button', { name: 'Take Length: up to 90 min out of the filters' }));
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Take Shelf: Movies out of the filters' }));
    fireEvent.click(screen.getByRole('button', { name: 'Take Shelf: Movies out of the filters' }));
    expect(screen.queryByRole('list', { name: 'Active filters' })).toBeNull();
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Choose filters' }));
    expect(JSON.parse(localStorage.getItem('snugshelf-surprise-u1-home') ?? 'null')).toEqual({});

    fireEvent.click(screen.getByRole('button', { name: 'Go' }));
    await screen.findByText('item page m3');
    expect(Object.fromEntries(calls[0] ?? [])).toEqual({});
  });

  it('drops the genre with the shelf chip, since the genres come from the chosen shelf', async () => {
    localStorage.setItem('snugshelf-surprise-u1-home', JSON.stringify({ libraryId: 'lib-m', genre: 'Drama', maxRuntime: 90 }));
    const { calls } = renderBlock(undefined, [() => json(card('m5'))]);
    await ready();
    await waitFor(() => { expect(chipTexts()).toEqual(['Shelf: Movies', 'Genre: Drama', 'Length: up to 90 min']); });

    fireEvent.click(screen.getByRole('button', { name: 'Take Shelf: Movies out of the filters' }));
    expect(chipTexts()).toEqual(['Length: up to 90 min']);
    expect(JSON.parse(localStorage.getItem('snugshelf-surprise-u1-home') ?? 'null')).toEqual({ maxRuntime: 90 });
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Take Length: up to 90 min out of the filters' }));

    fireEvent.click(screen.getByRole('button', { name: 'Go' }));
    await screen.findByText('item page m5');
    expect(Object.fromEntries(calls[0] ?? [])).toEqual({ maxRuntime: '90' });
  });

  it('shows no chip for a remembered shelf that is no longer selectable and does not send it', async () => {
    localStorage.setItem('snugshelf-surprise-u1-home', JSON.stringify({ libraryId: 'lib-d', unwatched: true }));
    const { calls } = renderBlock(undefined, [() => json(card('m4'))]);
    await ready();
    await waitFor(() => { expect(chipTexts()).toEqual(['Only unwatched']); });
    fireEvent.click(screen.getByRole('button', { name: 'Go' }));
    await screen.findByText('item page m4');
    expect(Object.fromEntries(calls[0] ?? [])).toEqual({ unwatched: 'true' });
  });

  it('says so inline when nothing fits and stays on the page', async () => {
    const { calls, router } = renderBlock(undefined, [() => new Response(null, { status: 204 })]);
    await ready();
    fireEvent.click(screen.getByRole('button', { name: 'Go' }));
    expect((await screen.findByRole('status')).textContent).toBe('Nothing on your shelves fits these filters.');
    expect(Object.fromEntries(calls[0] ?? [])).toEqual({});
    expect(router.state.location.pathname).toBe('/');

    const popover = await openFilters();
    fireEvent.change(within(popover).getByLabelText('Genre'), { target: { value: 'Drama' } });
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
    const popover = await openFilters();
    fireEvent.change(within(popover).getByLabelText('Shelf'), { target: { value: 'lib-m' } });
    fireEvent.change(within(popover).getByLabelText('Length'), { target: { value: '90' } });
    await waitFor(() => { expect(first.facetCalls).toContain('lib-m'); });
    cleanup();

    const again = renderBlock(undefined, [() => json(card('m1'))]);
    await ready();
    await waitFor(() => { expect(chipTexts()).toEqual(['Shelf: Movies', 'Length: up to 90 min']); });
    const reopened = await openFilters();
    expect(within(reopened).getByLabelText<HTMLSelectElement>('Shelf').value).toBe('lib-m');
    expect(within(reopened).getByLabelText<HTMLSelectElement>('Length').value).toBe('90');
    fireEvent.click(screen.getByRole('button', { name: 'Go' }));
    await screen.findByText('item page m1');
    expect(Object.fromEntries(again.calls[0] ?? [])).toEqual({ libraryId: 'lib-m', maxRuntime: '90' });
  });
});

describe('SurpriseBlock on a library Start tab', () => {
  it('has no shelf choice or chip, always sends its library and keeps its own filters', async () => {
    localStorage.setItem('snugshelf-surprise-u1-home', JSON.stringify({ libraryId: 'lib-m', genre: 'Drama' }));
    const { calls, facetCalls } = renderBlock('lib-s', [() => json(card('s1'))]);
    await ready();
    expect(chipTexts()).toEqual([]);
    const popover = await openFilters();
    expect(within(popover).queryByLabelText('Shelf')).toBeNull();
    expect(within(popover).getByLabelText<HTMLSelectElement>('Genre').value).toBe('');
    expect(document.activeElement).toBe(within(popover).getByLabelText('Genre'));
    expect(facetCalls).toEqual(['lib-s']);
    fireEvent.click(within(popover).getByLabelText('Only unwatched'));
    expect(chipTexts()).toEqual(['Only unwatched']);
    expect(JSON.parse(localStorage.getItem('snugshelf-surprise-u1-library:lib-s') ?? 'null')).toEqual({ unwatched: true });
    fireEvent.click(screen.getByRole('button', { name: 'Go' }));
    await screen.findByText('item page s1');
    expect(Object.fromEntries(calls[0] ?? [])).toEqual({ libraryId: 'lib-s', unwatched: 'true' });
  });
});
