import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { CarouselChoice } from '../browse/carouselChoice';
import { shelfKeys, type HomeShelf, type HomeShelves } from '../browse/shelves';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { SectionsPage } from './sections';
import { withLibraryTypes } from '../ui/testLibraryTypes';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const movies = { id: 'lib-a', name: 'Movies A', type: 'movies', deletingAt: null };
const shows = { id: 'lib-b', name: 'Shows B', type: 'shows', deletingAt: null };
const clips = { id: 'lib-c', name: 'Filler', type: 'clips', deletingAt: null };
const deleting = { id: 'lib-d', name: 'Old', type: 'movies', deletingAt: '2026-12-10T00:00:00Z' };

interface Server {
  stored: CarouselChoice | undefined;
  libraries: unknown[];
  readonly puts: CarouselChoice[];
  readonly gets: string[];
  me: Promise<void>;
  /** Holds every PUT until `release` is called; `null` answers at once. */
  hold: Promise<void> | null;
  reject: boolean;
  shelves: HomeShelves;
  readonly shelfPuts: HomeShelf[][];
}

const allOn: HomeShelf[] = shelfKeys.map((key) => ({ key, on: true }));

function server(stored: CarouselChoice | undefined, libraries: unknown[] = [movies, shows, clips, deleting]): Server {
  return { stored, libraries, puts: [], gets: [], me: Promise.resolve(), hold: null, reject: false, shelves: { stored: false, shelves: allOn }, shelfPuts: [] };
}

function renderSections(state: Server) {
  const fetch = async (request: Request) => {
    const path = new URL(request.url).pathname;
    if (request.method === 'GET') state.gets.push(path);
    if (path === '/api/v1/users/me') {
      await state.me;
      return json({ id: 'u1', name: 'Ada', ...(state.stored === undefined ? {} : { homeCarousel: state.stored }) });
    }
    if (path === '/api/v1/libraries') return json(state.libraries);
    if (path === '/api/v1/users/me/home-shelves') {
      if (request.method === 'PUT') {
        const body = (await request.json()) as { shelves: HomeShelf[] };
        state.shelfPuts.push(body.shelves);
        state.shelves = { stored: true, shelves: body.shelves };
      }
      return json(state.shelves);
    }
    if (path === '/api/v1/users/me/home-carousel' && request.method === 'PUT') {
      const body = (await request.json()) as CarouselChoice;
      state.puts.push(body);
      if (state.hold !== null) await state.hold;
      if (state.reject) return json({ code: 'request.invalid', status: 400, title: 'Invalid' }, 400);
      state.stored = { mode: body.mode, libraryIds: [...new Set(body.libraryIds)] };
      return json(state.stored);
    }
    return json({}, 501);
  };
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryTypes(fetch) }), events };
  const router = createRouter({ routeTree: createRootRoute({ component: SectionsPage }), history: createMemoryHistory({ initialEntries: ['/'] }) });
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

const modeGroup = () => screen.getByRole('group', { name: 'Selection' });
const radio = (name: string) => within(modeGroup()).getByRole<HTMLInputElement>('radio', { name });
const off = (input: HTMLInputElement) => input.matches(':disabled');
const shelvesGroup = () => screen.queryByRole('group', { name: 'From these shelves' });
const shelfBox = (name: string) => within(screen.getByRole('group', { name: 'From these shelves' })).getByRole<HTMLInputElement>('checkbox', { name });
const hint = 'With none ticked, the titles come from the shelves the server sets for everyone.';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
  localStorage.clear();
});

describe('sections: carousel selection (D152)', () => {
  it('renders the mode choice disabled while /users/me loads, then the stored mode', async () => {
    const state = server({ mode: 'newest', libraryIds: [] });
    let release: () => void = () => undefined;
    state.me = new Promise((resolve) => {
      release = resolve;
    });
    renderSections(state);
    expect(await screen.findByRole('group', { name: 'Selection' })).toBeDefined();
    expect(off(radio('Newest'))).toBe(true);
    expect(off(radio('Random'))).toBe(true);
    act(() => {
      release();
    });
    await waitFor(() => {
      expect(off(radio('Newest'))).toBe(false);
    });
    expect(radio('Newest').checked).toBe(true);
    expect(radio('Random').checked).toBe(false);
  });

  it('shows the shelves only in random mode: the selectable ones, ticked as stored, with the hint', async () => {
    const state = server({ mode: 'newest', libraryIds: ['lib-b'] });
    renderSections(state);
    await waitFor(() => {
      expect(off(radio('Newest'))).toBe(false);
    });
    expect(radio('Newest').checked).toBe(true);
    expect(shelvesGroup()).toBeNull();
    expect(screen.queryByText(hint)).toBeNull();

    fireEvent.click(radio('Random'));
    await waitFor(() => {
      expect(state.stored).toEqual({ mode: 'random', libraryIds: ['lib-b'] });
    });
    const group = screen.getByRole('group', { name: 'From these shelves' });
    expect(within(group).getAllByRole<HTMLInputElement>('checkbox').map((c) => c.checked)).toEqual([false, true]);
    expect(within(group).getAllByRole('checkbox').map((c) => c.closest('label')?.textContent)).toEqual(['Movies A', 'Shows B']);
    expect(screen.getByText(hint).id).toBe(group.getAttribute('aria-describedby'));
  });

  it('two quick ticks end in one stored state with both shelves', async () => {
    const state = server({ mode: 'random', libraryIds: [] });
    let release: () => void = () => undefined;
    state.hold = new Promise((resolve) => {
      release = resolve;
    });
    const client = renderSections(state);
    await waitFor(() => {
      expect(shelvesGroup()).not.toBeNull();
    });
    fireEvent.click(shelfBox('Movies A'));
    fireEvent.click(shelfBox('Shows B'));
    expect(shelfBox('Movies A').checked).toBe(true);
    expect(shelfBox('Shows B').checked).toBe(true);
    await waitFor(() => {
      expect(state.puts).toHaveLength(1);
    });
    act(() => {
      state.hold = null;
      release();
    });
    await waitFor(() => {
      expect(state.puts).toHaveLength(2);
    });
    await waitFor(() => {
      expect(client.getQueryData<{ homeCarousel: CarouselChoice }>(['users', 'me'])?.homeCarousel).toEqual({ mode: 'random', libraryIds: ['lib-a', 'lib-b'] });
    });
    expect(state.puts).toEqual([
      { mode: 'random', libraryIds: ['lib-a'] },
      { mode: 'random', libraryIds: ['lib-a', 'lib-b'] },
    ]);
    expect(state.stored).toEqual({ mode: 'random', libraryIds: ['lib-a', 'lib-b'] });
    expect(shelfBox('Movies A').checked).toBe(true);
    expect(shelfBox('Shows B').checked).toBe(true);
  });

  it('a 400 refetches /users/me and the libraries and keeps the error visible', async () => {
    const state = server({ mode: 'random', libraryIds: [] });
    renderSections(state);
    await waitFor(() => {
      expect(shelvesGroup()).not.toBeNull();
    });
    state.reject = true;
    state.libraries = [shows];
    const before = { me: state.gets.filter((p) => p === '/api/v1/users/me').length, libraries: state.gets.filter((p) => p === '/api/v1/libraries').length };
    fireEvent.click(shelfBox('Movies A'));
    expect((await screen.findByRole('alert')).textContent).toBe('The request is not valid.');
    await waitFor(() => {
      expect(within(screen.getByRole('group', { name: 'From these shelves' })).getAllByRole('checkbox')).toHaveLength(1);
    });
    expect(state.gets.filter((p) => p === '/api/v1/users/me').length).toBe(before.me + 1);
    expect(state.gets.filter((p) => p === '/api/v1/libraries').length).toBe(before.libraries + 1);
    expect(shelfBox('Shows B').checked).toBe(false);
    expect(screen.getByRole('alert').textContent).toBe('The request is not valid.');
  });

  it('without selectable shelves a hint replaces the checkboxes', async () => {
    renderSections(server({ mode: 'random', libraryIds: [] }, [clips, deleting]));
    await waitFor(() => {
      expect(shelvesGroup()).not.toBeNull();
    });
    expect(within(shelvesGroup() as HTMLElement).queryAllByRole('checkbox')).toEqual([]);
    expect(screen.getByText('No shelves to pick from yet.')).toBeDefined();
    expect(screen.queryByText(hint)).toBeNull();
  });

  it('stays editable while the carousel section is off and says it is hidden here', async () => {
    const state = server(undefined);
    state.shelves = { stored: true, shelves: [{ key: 'featured', on: false }] };
    renderSections(state);
    await waitFor(() => {
      expect(off(radio('Newest'))).toBe(false);
    });
    expect(await screen.findByText('This section is hidden here. Your selection stays saved.')).toBeDefined();
    expect(radio('Newest').checked).toBe(true);
    fireEvent.click(radio('Random'));
    await waitFor(() => {
      expect(state.stored).toEqual({ mode: 'random', libraryIds: [] });
    });
  });
});

const keysOf = (shelves: readonly HomeShelf[]) => shelves.map((s) => `${s.key}=${s.on ? 'on' : 'off'}`);
const sectionLabels = () =>
  screen
    .getAllByRole('listitem')
    .filter((li) => li.dataset.shelf !== undefined)
    .map((li) => li.querySelector('.switch-label')?.textContent);
const defaultLabels = ['On your shelf', 'Within reach', 'Recommended for you', 'Fresh on the shelf', 'Surprise me', 'Next up', 'To-watch shelf', 'Up for deletion'];

describe('sections: order and switches on the server', () => {
  it('lists the sections in the stored order, ignores unknown keys and sends them back unchanged on a move', async () => {
    const state = server({ mode: 'newest', libraryIds: [] });
    state.shelves = {
      stored: true,
      shelves: [{ key: 'watchlist', on: false }, { key: 'app:queue', on: true }, ...allOn.filter((s) => s.key !== 'watchlist')],
    };
    renderSections(state);
    const up = await screen.findByRole<HTMLButtonElement>('button', { name: 'Move On your shelf up' });
    await waitFor(() => {
      expect(up.disabled).toBe(false);
    });
    expect(sectionLabels()).toEqual(['To-watch shelf', 'On your shelf', 'Within reach', 'Recommended for you', 'Fresh on the shelf', 'Surprise me', 'Next up', 'Up for deletion']);
    expect(screen.getByRole<HTMLInputElement>('switch', { name: 'To-watch shelf' }).checked).toBe(false);

    fireEvent.click(up);

    await waitFor(() => {
      expect(state.shelfPuts).toHaveLength(1);
    });
    expect(keysOf(state.shelfPuts[0] ?? []).slice(0, 4)).toEqual(['featured=on', 'app:queue=on', 'watchlist=off', 'continue-watching=on']);
    expect(sectionLabels().slice(0, 2)).toEqual(['On your shelf', 'To-watch shelf']);
    expect(screen.getByRole('status').textContent).toBe('On your shelf, position 1 of 8');
    // At the top the up button is disabled, so the focus moves to the down button of the same section.
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Move On your shelf down' }));
  });

  it('moves a section down, keeps the focus on its button and disables the ends', async () => {
    const state = server({ mode: 'newest', libraryIds: [] });
    renderSections(state);
    const down = await screen.findByRole<HTMLButtonElement>('button', { name: 'Move Within reach down' });
    await waitFor(() => {
      expect(down.disabled).toBe(false);
    });
    expect(sectionLabels()).toEqual(defaultLabels);
    expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Move On your shelf up' }).disabled).toBe(true);
    expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Move Up for deletion down' }).disabled).toBe(true);
    down.focus();

    fireEvent.click(down);

    expect(sectionLabels().slice(0, 3)).toEqual(['On your shelf', 'Recommended for you', 'Within reach']);
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Move Within reach down' }));
    await waitFor(() => {
      expect(keysOf(state.shelves.shelves).slice(0, 3)).toEqual(['featured=on', 'recommendations=on', 'continue-watching=on']);
    });
    expect(state.shelves.stored).toBe(true);
  });

  it('a switch stores the whole list with the section off', async () => {
    const state = server({ mode: 'newest', libraryIds: [] });
    renderSections(state);
    const next = await screen.findByRole<HTMLInputElement>('switch', { name: 'Next up' });
    await waitFor(() => {
      expect(next.disabled).toBe(false);
    });

    fireEvent.click(next);

    await waitFor(() => {
      expect(state.shelfPuts).toHaveLength(1);
    });
    expect(keysOf(state.shelfPuts[0] ?? [])).toEqual(keysOf(allOn.map((s) => (s.key === 'next-up' ? { ...s, on: false } : s))));
    expect(screen.getByRole<HTMLInputElement>('switch', { name: 'Next up' }).checked).toBe(false);
  });

  it('imports the choice this browser kept once, then shows it from the server', async () => {
    localStorage.setItem('snugshelf-shelves-u1', JSON.stringify({ surprise: false }));
    const state = server({ mode: 'newest', libraryIds: [] });
    renderSections(state);

    await waitFor(() => {
      expect(state.shelves.stored).toBe(true);
    });
    expect(state.shelfPuts).toEqual([allOn.map((s) => (s.key === 'surprise' ? { ...s, on: false } : s))]);
    await waitFor(() => {
      expect(localStorage.getItem('snugshelf-shelves-u1')).toBeNull();
    });
    expect(screen.getByRole<HTMLInputElement>('switch', { name: 'Surprise me' }).checked).toBe(false);
  });
});
