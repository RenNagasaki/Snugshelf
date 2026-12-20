import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router';
import { cleanup, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { Fragment } from 'react';
import { withLibraryTypes } from '../ui/testLibraryTypes';
import { readLibraryIds, rememberLibraryIds, useLibraryLinks } from './LibraryNav';

function LibraryNav() {
  return useLibraryLinks().map((l) => <Fragment key={l.key}>{l.link}</Fragment>);
}

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });

const libraries = [
  { id: 'a', name: 'Anime', type: 'shows', deletingAt: null },
  { id: 'm', name: 'Movies', type: 'movies', deletingAt: null },
  { id: 'x', name: 'Old', type: 'movies', deletingAt: '2026-11-01T00:00:00Z' },
];

function renderNav(path = '/', fetch: () => Promise<Response> = () => Promise.resolve(json(libraries))) {
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryTypes(fetch) }), events: {} as unknown as EventHub };
  const root = createRootRoute({
    component: () => (
      <>
        <nav aria-label="Main">
          <LibraryNav />
        </nav>
        <Outlet />
      </>
    ),
  });
  const home = createRoute({ getParentRoute: () => root, path: '/', component: () => <h2>home</h2> });
  const library = createRoute({ getParentRoute: () => root, path: '/library/$id', component: () => <h2>library</h2> });
  const router = createRouter({ routeTree: root.addChildren([home, library]), history: createMemoryHistory({ initialEntries: [path] }) });
  return render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
  localStorage.clear();
});

describe('Bibliotheken in der Hauptnavigation', () => {
  it('keys every link as library:<id> and labels it with the name', async () => {
    function Probe() {
      return (
        <ul aria-label="probe">
          {useLibraryLinks().map((l) => (
            <li key={l.key}>{`${l.key}|${l.label}|${String(l.placeholder === true)}`}</li>
          ))}
        </ul>
      );
    }
    const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryTypes(() => Promise.resolve(json(libraries))) }), events: {} as unknown as EventHub };
    render(
      <ServicesProvider services={services}>
        <QueryClientProvider client={new QueryClient()}>
          <Probe />
        </QueryClientProvider>
      </ServicesProvider>,
    );
    await waitFor(() => {
      expect(screen.getAllByRole('listitem').map((li) => li.textContent)).toEqual(['library:a|Anime|false', 'library:m|Movies|false']);
    });
  });

  it('every visible library is its own link, deleting ones are left out', async () => {
    renderNav();
    expect(await screen.findByRole('link', { name: 'Anime' })).toBeDefined();
    expect(screen.getByRole('link', { name: 'Movies' }).getAttribute('href')).toBe('/library/m');
    expect(screen.queryByRole('link', { name: 'Old' })).toBeNull();
  });

  it('clips libraries get no link', async () => {
    renderNav('/', () =>
      Promise.resolve(json([{ id: 'm', name: 'Movies', type: 'movies', deletingAt: null }, { id: 'c', name: 'Filler', type: 'clips', deletingAt: null }])),
    );
    expect(await screen.findByRole('link', { name: 'Movies' })).toBeDefined();
    expect(screen.queryByRole('link', { name: 'Filler' })).toBeNull();
    expect(screen.getAllByRole('link')).toHaveLength(1);
  });

  it('a library of a type this WebUI does not draw gets no link, also when its addon is disabled', async () => {
    renderNav('/', () =>
      Promise.resolve(
        json([
          { id: 'm', name: 'Movies', type: 'movies', deletingAt: null },
          { id: 'b', name: 'Books', type: 'books', deletingAt: null },
          { id: 'g', name: 'Gone', type: 'gone', typeAvailable: false, deletingAt: null },
          { id: 'y', name: 'Tube', type: 'youtube', deletingAt: null },
        ]),
      ),
    );
    expect(await screen.findByRole('link', { name: 'Movies' })).toBeDefined();
    expect(screen.getAllByRole('link').map((l) => l.textContent)).toEqual(['Movies', 'Tube']);
  });

  it('on a library page, that library is marked as current', async () => {
    renderNav('/library/a');
    expect((await screen.findByRole('link', { name: 'Anime' })).getAttribute('aria-current')).toBe('page');
    expect(screen.getByRole('link', { name: 'Movies' }).getAttribute('aria-current')).toBeNull();
  });
});

describe('Platz der Regale beim Laden (D128, CLS)', () => {
  it('while loading, reserves one slot per library remembered from the last load', async () => {
    rememberLibraryIds(['a', 'b', 'c']);
    const { container } = renderNav('/', () => new Promise<Response>(() => undefined));
    await screen.findByRole('navigation', { name: 'Main' });
    expect(container.querySelectorAll('.sidebar-slot[aria-hidden="true"]')).toHaveLength(3);
    expect(screen.queryAllByRole('link')).toHaveLength(0);
  });

  it('after loading, remembers the visible libraries only and drops the slots', async () => {
    rememberLibraryIds(['a', 'b', 'c', 'd', 'e']);
    const { container } = renderNav();
    await screen.findByRole('link', { name: 'Anime' });
    expect(container.querySelectorAll('.sidebar-slot')).toHaveLength(0);
    await waitFor(() => {
      expect(readLibraryIds()).toEqual(['a', 'm']);
    });
  });

  it('on an error, keeps no empty slots', async () => {
    rememberLibraryIds(['a', 'm']);
    const { container } = renderNav('/', () => Promise.resolve(new Response('{}', { status: 500, headers: { 'Content-Type': 'application/json' } })));
    await waitFor(() => {
      expect(container.querySelectorAll('.sidebar-slot')).toHaveLength(0);
    });
    expect(readLibraryIds()).toEqual(['a', 'm']);
  });

  it('reads nothing usable as no reservation and at most 50 libraries', () => {
    const storage = (value: string | null) => ({ getItem: () => value });
    expect(readLibraryIds(storage(null))).toEqual([]);
    expect(readLibraryIds(storage('abc'))).toEqual([]);
    expect(readLibraryIds(storage('{"a":1}'))).toEqual([]);
    expect(readLibraryIds(storage('["a", 2, "", "b"]'))).toEqual(['a', 'b']);
    expect(readLibraryIds(storage(JSON.stringify(Array.from({ length: 60 }, (_, i) => `l${String(i)}`))))).toHaveLength(50);
    expect(readLibraryIds({ getItem: () => { throw new Error('denied'); } })).toEqual([]);
    expect(readLibraryIds(null)).toEqual([]);
  });
});
