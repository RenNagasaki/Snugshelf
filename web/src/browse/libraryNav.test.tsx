import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router';
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { LibraryNav } from './LibraryNav';

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });

const libraries = [
  { id: 'a', name: 'Anime', deletingAt: null },
  { id: 'm', name: 'Movies', deletingAt: null },
  { id: 'x', name: 'Old', deletingAt: '2026-11-01T00:00:00Z' },
];

function renderNav(path = '/') {
  const fetch = () => Promise.resolve(json(libraries));
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events: {} as unknown as EventHub };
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
  render(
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
});

describe('Bibliotheken in der Hauptnavigation', () => {
  it('every visible library is its own link, deleting ones are left out', async () => {
    renderNav();
    expect(await screen.findByRole('link', { name: 'Anime' })).toBeDefined();
    expect(screen.getByRole('link', { name: 'Movies' }).getAttribute('href')).toBe('/library/m');
    expect(screen.queryByRole('link', { name: 'Old' })).toBeNull();
  });

  it('on a library page, that library is marked as current', async () => {
    renderNav('/library/a');
    expect((await screen.findByRole('link', { name: 'Anime' })).getAttribute('aria-current')).toBe('page');
    expect(screen.getByRole('link', { name: 'Movies' }).getAttribute('aria-current')).toBeNull();
  });
});
