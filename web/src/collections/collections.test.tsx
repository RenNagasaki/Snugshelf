import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import { PersonFilter } from '../browse/filters/PersonFilter';
import type { GridSearch } from '../browse/gridState';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import type { ItemCard } from '../ui/items';
import { AddToCollectionMenu } from './AddToCollectionButton';
import { moveId, smartFilterOf, type CollectionView } from './api';
import { CreateCollectionDialog } from './CollectionList';
import { CollectionPage } from './CollectionPage';
import { withLibraryApi } from '../ui/testLibraryTypes';

const userState = { watched: false, playCount: 0, favorite: false, watchlist: false, rating: null, lastPlayedAt: null, positionTicks: 0, unwatchedCount: null };
const card = (id: string): ItemCard => ({
  id, libraryId: 'lib', kind: 'movie', title: `Title ${id}`, year: null, indexNumber: null, parentIndexNumber: null, showId: null,
  showTitle: null, poster: null, userState,
});
const collection = (over: Partial<CollectionView> = {}): CollectionView => ({
  id: 'c1', name: 'Evening', kind: 'manual', provider: null, shared: false, libraryId: 'lib', canEdit: true, itemCount: 0, preview: [], ...over,
});

const json = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }));

function services(fetch: (request: Request) => Promise<Response>, role = 'user'): AppServices {
  const state: AuthState = { status: 'signedIn', userId: 'u1', role, deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  return { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryApi(fetch) }), events: { subscribe: () => () => undefined } as unknown as EventHub };
}

async function renderRouted(fetch: (request: Request) => Promise<Response>, element: () => ReactNode, role = 'user') {
  const root = createRootRoute({ component: () => <Outlet /> });
  const page = createRoute({ getParentRoute: () => root, path: '/collections/$id', component: element });
  const library = createRoute({ getParentRoute: () => root, path: '/library/$id', component: () => <p>library page</p> });
  const home = createRoute({ getParentRoute: () => root, path: '/', component: () => <p>home page</p> });
  const router = createRouter({ routeTree: root.addChildren([page, library, home]), history: createMemoryHistory({ initialEntries: ['/collections/c1'] }) });
  render(
    <ServicesProvider services={services(fetch, role)}>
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

function renderPlain(fetch: (request: Request) => Promise<Response>, element: ReactNode) {
  render(
    <ServicesProvider services={services(fetch)}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{element}</QueryClientProvider>
    </ServicesProvider>,
  );
}

const iconOf = (button: HTMLElement) => [button.textContent, button.getAttribute('data-tip'), button.querySelector('path')?.getAttribute('d')];

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('moveId', () => {
  it('moves one place and stays put at the edges or for an unknown id', () => {
    expect(moveId(['a', 'b', 'c'], 'c', -1)).toEqual(['a', 'c', 'b']);
    expect(moveId(['a', 'b', 'c'], 'a', 1)).toEqual(['b', 'a', 'c']);
    expect(moveId(['a', 'b'], 'a', -1)).toEqual(['a', 'b']);
    expect(moveId(['a', 'b'], 'b', 1)).toEqual(['a', 'b']);
    expect(moveId(['a', 'b'], 'x', 1)).toEqual(['a', 'b']);
  });
});

describe('smartFilterOf', () => {
  it('keeps genre, years, resolution and people with role, never watched or sorting', () => {
    const search: GridSearch = { genre: 'Horror', yearFrom: 1980, yearTo: 1999, resolution: 'hd', personId: ['p1'], role: 'director', watched: true, sort: 'year', desc: true };
    expect(smartFilterOf(search)).toEqual({ genre: 'Horror', yearFrom: 1980, yearTo: 1999, resolution: 'hd', personIds: ['p1'], role: 'director' });
  });

  it('is null when only viewer filters or sorting are set', () => {
    expect(smartFilterOf({ watched: false, sort: 'rating' })).toBeNull();
    expect(smartFilterOf({})).toBeNull();
  });

  it('drops a role without people', () => {
    expect(smartFilterOf({ genre: 'Drama', role: 'cast' })).toEqual({ genre: 'Drama' });
  });
});

describe('CollectionPage', () => {
  const page = (over: Partial<CollectionView>, ids: string[]) => ({ collection: collection({ itemCount: ids.length, ...over }), items: ids.map(card), nextCursor: null });

  it('reorders a manual collection with the full visible order and takes a title out', async () => {
    const bodies: unknown[] = [];
    await renderRouted(async (request) => {
      if (request.method === 'PUT') {
        bodies.push(await request.json());
        return json(collection());
      }
      return json(page({}, ['a', 'b', 'c']));
    }, () => <CollectionPage id="c1" />);
    const down = await screen.findByRole('button', { name: 'Move Title a back' });
    expect(iconOf(down)).toEqual(['', 'Move Title a back', iconPaths.down]);
    expect(screen.getByRole('button', { name: 'Move Title a forward' }).hasAttribute('disabled')).toBe(true);
    expect(screen.getByRole('button', { name: 'Move Title c back' }).hasAttribute('disabled')).toBe(true);
    fireEvent.click(down);
    await waitFor(() => {
      expect(bodies).toEqual([{ add: null, remove: null, order: ['b', 'a', 'c'] }]);
    });
    const out = screen.getByRole('button', { name: 'Take Title b out' });
    expect(iconOf(out)).toEqual(['', 'Take Title b out', iconPaths.cross]);
    fireEvent.click(out);
    await waitFor(() => {
      expect(bodies[1]).toEqual({ add: null, remove: ['b'], order: null });
    });
  });

  it('shows a TMDB collection read-only without arranging, renaming or deleting', async () => {
    await renderRouted(() => json(page({ kind: 'provider', provider: 'tmdb', shared: true, canEdit: false }, ['a', 'b'])), () => <CollectionPage id="c1" />);
    expect(await screen.findByText(/comes from the metadata/)).toBeDefined();
    expect(screen.queryByRole('button', { name: /Move/ })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Delete collection' })).toBeNull();
    expect(screen.queryByLabelText('Name')).toBeNull();
  });

  it('shows the saved filter of a smart collection and no arranging', async () => {
    await renderRouted(
      () => json(page({ kind: 'smart', shared: true, canEdit: false, filter: { genre: 'Horror', yearFrom: 1990 } }, ['a'])),
      () => <CollectionPage id="c1" />,
    );
    const filter = await screen.findByRole('list', { name: 'Filter of the collection' });
    expect([...filter.querySelectorAll('li')].map((li) => li.textContent)).toEqual(['Genre: Horror', 'From 1990']);
    expect(screen.queryByRole('button', { name: /Take/ })).toBeNull();
  });

  it('shows the not-found state for an unknown or hidden collection', async () => {
    await renderRouted(() => json({ code: 'collection.not_found', status: 404, title: 'x' }, 404), () => <CollectionPage id="c1" />);
    expect(await screen.findByRole('heading', { name: 'Collection not found' })).toBeDefined();
    expect(screen.getByRole('link', { name: 'Go to “For you”' }).getAttribute('href')).toBe('/');
  });

  it('deletes only after the confirmation and goes back to the library', async () => {
    const methods: string[] = [];
    const router = await renderRouted((request) => {
      methods.push(request.method);
      return request.method === 'DELETE' ? Promise.resolve(new Response(null, { status: 204 })) : json(page({}, ['a']));
    }, () => <CollectionPage id="c1" />);
    fireEvent.click(await screen.findByRole('button', { name: 'Delete collection' }));
    expect(methods).not.toContain('DELETE');
    fireEvent.click(screen.getByRole('button', { name: 'Yes, delete' }));
    await waitFor(() => {
      expect(router.state.location.pathname).toBe('/library/lib');
    });
    expect(methods.filter((m) => m === 'DELETE')).toHaveLength(1);
  });
});

describe('AddToCollectionMenu', () => {
  it('offers only manual collections the user may change and takes a contained title out', async () => {
    const calls: { url: string; method: string; body: unknown }[] = [];
    renderPlain(async (request) => {
      calls.push({ url: request.url, method: request.method, body: request.method === 'GET' ? null : await request.json() });
      if (request.method === 'PUT') return json(collection());
      return json([
        collection({ id: 'm1', name: 'Mine', containsItem: true }),
        collection({ id: 'm2', name: 'Shared', shared: true, containsItem: false }),
        collection({ id: 's1', name: 'Smart one', kind: 'smart' }),
        collection({ id: 't1', name: 'Saga', kind: 'provider', provider: 'tmdb', canEdit: false }),
        collection({ id: 'r1', name: 'Read only', canEdit: false }),
      ]);
    }, <AddToCollectionMenu libraryId="lib" itemIds={['a']} label="Add Title a to a collection" />);
    const button = screen.getByRole('button', { name: 'Add Title a to a collection' });
    expect(iconOf(button)).toEqual(['', 'Add Title a to a collection', iconPaths.collection]);
    fireEvent.click(button);
    const mine = await screen.findByRole('button', { name: /^Mine/ });
    expect(screen.getAllByRole('listitem').map((li) => li.textContent)).toEqual(['MineOnly for you', 'Shared']);
    expect(mine.getAttribute('aria-pressed')).toBe('true');
    expect(calls[0]?.url).toBe('http://test/api/v1/libraries/lib/collections?itemId=a');
    fireEvent.click(mine);
    expect((await screen.findByRole('status')).textContent).toBe('Taken out of Mine.');
    expect(calls.find((c) => c.method === 'PUT')).toEqual({ url: 'http://test/api/v1/collections/m1/items', method: 'PUT', body: { add: null, remove: ['a'], order: null } });
  });

  it('adds several selected titles and creates a new personal collection with them', async () => {
    const bodies: unknown[] = [];
    let done = 0;
    renderPlain(async (request) => {
      if (request.method === 'POST') {
        bodies.push(await request.json());
        return json(collection({ name: 'New one' }), 201);
      }
      return json([]);
    }, <AddToCollectionMenu libraryId="lib" itemIds={['a', 'b']} label="Add 2 titles" onDone={() => { done += 1; }} />);
    fireEvent.click(screen.getByRole('button', { name: 'Add 2 titles' }));
    expect(await screen.findByText(/No collection you may change yet/)).toBeDefined();
    fireEvent.change(screen.getByLabelText('New collection'), { target: { value: '  New one ' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create collection' }));
    expect((await screen.findByRole('status')).textContent).toBe('Added 2 titles to New one.');
    expect(bodies).toEqual([{ libraryId: 'lib', name: 'New one', kind: 'manual', itemIds: ['a', 'b'] }]);
    expect(done).toBe(1);
  });
});

describe('CreateCollectionDialog', () => {
  it('saves a grid filter as a smart collection; the shared switch is for admins only', async () => {
    const bodies: unknown[] = [];
    const router = await renderRouted(
      async (request) => {
        if (request.method === 'POST') {
          bodies.push(await request.json());
          return json(collection({ id: 'c9', kind: 'smart' }), 201);
        }
        return json([]);
      },
      () => <CreateCollectionDialog libraryId="lib" filter={{ genre: 'Horror' }} onClose={() => undefined} />,
      'admin',
    );
    expect(screen.getByRole('heading', { name: 'Save filter as collection' })).toBeDefined();
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Grusel' } });
    fireEvent.click(screen.getByLabelText('For everyone with access to this shelf'));
    fireEvent.click(screen.getByRole('button', { name: 'Create collection' }));
    await waitFor(() => {
      expect(router.state.location.pathname).toBe('/collections/c9');
    });
    expect(bodies).toEqual([{ libraryId: 'lib', name: 'Grusel', kind: 'smart', shared: true, filter: { genre: 'Horror' } }]);
  });

  it('has no shared switch for a user', async () => {
    await renderRouted(() => json([]), () => <CreateCollectionDialog libraryId="lib" onClose={() => undefined} />);
    expect(screen.getByRole('heading', { name: 'New collection' })).toBeDefined();
    expect(screen.queryByLabelText('For everyone with access to this shelf')).toBeNull();
  });
});

const P1 = '0193a5d0-0000-7000-8000-000000000001';
const P2 = '0193a5d0-0000-7000-8000-000000000002';

describe('PersonFilter', () => {
  it('names chosen people, takes one out and changes the role', async () => {
    const changes: GridSearch[] = [];
    renderPlain(
      () => json([{ id: P1, name: 'Ridley Scott', photoUrl: null, itemCount: 3 }, { id: P2, name: 'Sigourney Weaver', photoUrl: null, itemCount: 2 }]),
      <PersonFilter libraryId="lib" search={{ genre: 'Horror', personId: [P1, P2] }} onChange={(next) => { changes.push(next); }} />,
    );
    const out = await screen.findByRole('button', { name: 'Take Ridley Scott out of the filter' });
    expect(iconOf(out)).toEqual(['', 'Take Ridley Scott out of the filter', iconPaths.cross]);
    fireEvent.click(out);
    fireEvent.change(screen.getByLabelText('Role'), { target: { value: 'director' } });
    expect(changes).toEqual([
      { genre: 'Horror', personId: [P2] },
      { genre: 'Horror', personId: [P1, P2], role: 'director' },
    ]);
  });

  it('drops the role with the last person', async () => {
    const changes: GridSearch[] = [];
    renderPlain(
      () => json([{ id: P1, name: 'Ridley Scott', photoUrl: null, itemCount: 3 }]),
      <PersonFilter libraryId="lib" search={{ personId: [P1], role: 'cast' }} onChange={(next) => { changes.push(next); }} />,
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Take Ridley Scott out of the filter' }));
    expect(changes).toEqual([{}]);
  });
});
