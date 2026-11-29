import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRoute, createRouter, Link, RouterProvider } from '@tanstack/react-router';
import { cleanup, render, screen, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { noSlots } from '../item/slots';
import { rootRoute, type NavEntry } from './root';

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });

function services(role: 'admin' | 'user'): AppServices {
  const state: AuthState = { status: 'signedIn', userId: 'u1', role, deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  const fetch = (request: Request) => Promise.resolve(json(new URL(request.url).pathname === '/api/v1/users/me' ? { name: 'Ada Admin' } : {}));
  return { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events: {} as unknown as EventHub };
}

const nav: readonly NavEntry[] = [
  { order: 5, group: 'main', visible: 'signedIn', Link: () => <Link to="/">Home</Link> },
  { order: 10, group: 'admin', visible: 'admin', Link: () => <Link to="/admin">Dashboard</Link> },
  { order: 20, group: 'admin', visible: 'admin', Link: () => <Link to="/admin/users">Users</Link> },
];

function renderAt(path: string, role: 'admin' | 'user') {
  const home = createRoute({ getParentRoute: () => rootRoute, path: '/', component: () => <h2>home page</h2> });
  const dashboard = createRoute({ getParentRoute: () => rootRoute, path: '/admin', component: () => <h2>dashboard page</h2> });
  const users = createRoute({ getParentRoute: () => rootRoute, path: '/admin/users', component: () => <h2>users page</h2> });
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const appServices = services(role);
  const router = createRouter({
    routeTree: rootRoute.addChildren([home, dashboard, users]),
    history: createMemoryHistory({ initialEntries: [path] }),
    context: { nav, slots: noSlots, queryClient, services: appServices },
  });
  render(
    <ServicesProvider services={appServices}>
      <QueryClientProvider client={queryClient}>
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

describe('Admin-Bereich (D118)', () => {
  it('normale Seiten zeigen nur den Knopf „Admin“, keine Verwaltungslinks', async () => {
    renderAt('/', 'admin');
    await screen.findByRole('heading', { name: 'home page' });

    const header = screen.getByRole('banner');
    expect(within(header).getByRole('link', { name: 'Admin' }).getAttribute('href')).toBe('/admin');
    expect(screen.queryByRole('navigation', { name: 'Administration' })).toBeNull();
    expect(screen.queryByRole('link', { name: 'Users' })).toBeNull();
  });

  it('Admin-Seiten tragen die Seitenleiste mit allen Verwaltungslinks', async () => {
    renderAt('/admin/users', 'admin');
    await screen.findByRole('heading', { name: 'users page' });

    const side = screen.getByRole('navigation', { name: 'Administration' });
    expect(within(side).getAllByRole('link').map((a) => a.textContent)).toEqual(['Dashboard', 'Users']);
    expect(within(side).getByRole('link', { name: 'Users' }).getAttribute('aria-current')).toBe('page');
  });

  it('das Dashboard selbst zählt zum Admin-Bereich', async () => {
    renderAt('/admin', 'admin');
    await screen.findByRole('heading', { name: 'dashboard page' });

    expect(screen.getByRole('navigation', { name: 'Administration' })).toBeDefined();
  });

  it('User sehen weder Knopf noch Seitenleiste, auch unter /admin', async () => {
    renderAt('/admin/users', 'user');
    await screen.findByRole('heading', { name: 'users page' });

    expect(within(screen.getByRole('banner')).queryByRole('link', { name: 'Admin' })).toBeNull();
    expect(screen.queryByRole('navigation', { name: 'Administration' })).toBeNull();
  });
});
