import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { NavCompactContext } from '../ui/navCompact';
import { LibraryNav } from './LibraryNav';

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });

const libraries = [
  { id: 'a', name: 'Anime', deletingAt: null },
  { id: 'm', name: 'Movies', deletingAt: null },
  { id: 'x', name: 'Old', deletingAt: '2026-11-01T00:00:00Z' },
];

function renderNav(compact: boolean, path = '/') {
  const fetch = () => Promise.resolve(json(libraries));
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events: {} as unknown as EventHub };
  const root = createRootRoute({
    component: () => (
      <NavCompactContext.Provider value={compact}>
        <nav aria-label="Main">
          <LibraryNav />
        </nav>
        <Outlet />
      </NavCompactContext.Provider>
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
  it('with room, every visible library is its own link, deleting ones are left out', async () => {
    renderNav(false);
    expect(await screen.findByRole('link', { name: 'Anime' })).toBeDefined();
    expect(screen.getByRole('link', { name: 'Movies' }).getAttribute('href')).toBe('/library/m');
    expect(screen.queryByRole('link', { name: 'Old' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Libraries' })).toBeNull();
  });

  it('compact, the libraries sit behind one closed "Libraries" button that opens and closes again', async () => {
    renderNav(true);
    const toggle = await screen.findByRole('button', { name: 'Libraries' });
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect(screen.queryByRole('link', { name: 'Anime' })).toBeNull();

    fireEvent.click(toggle);
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    expect(screen.getAllByRole('link').map((a) => a.textContent)).toEqual(['Anime', 'Movies']);

    fireEvent.keyDown(screen.getByRole('link', { name: 'Movies' }), { key: 'Escape' });
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(toggle);
  });

  it('compact on a library page, the button shows as active and the menu marks that library', async () => {
    renderNav(true, '/library/a');
    const toggle = await screen.findByRole('button', { name: 'Libraries' });
    expect(toggle.classList.contains('active')).toBe(true);
    fireEvent.click(toggle);
    expect(screen.getByRole('link', { name: 'Anime' }).getAttribute('aria-current')).toBe('page');
  });
});
