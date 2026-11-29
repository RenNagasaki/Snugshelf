import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRoute, createRouter, Link, RouterProvider } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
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
  { order: 7, group: 'library', visible: 'signedIn', Link: () => <Link to="/">Movies</Link> },
  { order: 9, group: 'mine', visible: 'signedIn', Link: () => <Link to="/">Playlists</Link> },
  { order: 10, group: 'account', visible: 'signedIn', Link: () => <Link to="/">Account</Link> },
  { order: 10, group: 'admin', visible: 'admin', Link: () => <Link to="/admin">Dashboard</Link> },
  { order: 20, group: 'admin', visible: 'admin', Link: () => <Link to="/admin/users">Users</Link> },
  { order: 10, group: 'settings', visible: 'signedIn', Link: () => <Link to="/account">Profile and security</Link> },
];

function renderAt(path: string, role: 'admin' | 'user') {
  const home = createRoute({ getParentRoute: () => rootRoute, path: '/', component: () => <h2>home page</h2> });
  const dashboard = createRoute({ getParentRoute: () => rootRoute, path: '/admin', component: () => <h2>dashboard page</h2> });
  const users = createRoute({ getParentRoute: () => rootRoute, path: '/admin/users', component: () => <h2>users page</h2> });
  const account = createRoute({ getParentRoute: () => rootRoute, path: '/account', component: () => <h2>account page</h2> });
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const appServices = services(role);
  const router = createRouter({
    routeTree: rootRoute.addChildren([home, dashboard, users, account]),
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

describe('Seitenleiste (D129)', () => {
  it('groups the main navigation under labels, account links and Admin sit at the bottom', async () => {
    renderAt('/', 'admin');
    await screen.findByRole('heading', { name: 'home page' });

    const nav = screen.getByRole('navigation', { name: 'Main navigation' });
    expect(within(nav).getAllByRole('link').map((a) => a.textContent)).toEqual(['Home', 'Movies', 'Playlists']);
    expect(within(nav).getByText('Libraries').parentElement?.textContent).toBe('LibrariesMovies');
    expect(within(nav).getByText('My media').parentElement?.textContent).toBe('My mediaPlaylists');
    const banner = screen.getByRole('banner');
    expect(within(banner).getByRole('link', { name: 'Account' })).toBeDefined();
    expect(within(nav).queryByRole('link', { name: 'Account' })).toBeNull();
  });

  it('administration replaces the main navigation and offers a way back to the app', async () => {
    renderAt('/admin/users', 'admin');
    await screen.findByRole('heading', { name: 'users page' });

    expect(screen.queryByRole('navigation', { name: 'Main navigation' })).toBeNull();
    expect(within(screen.getByRole('banner')).getByRole('link', { name: 'Back to app' }).getAttribute('href')).toBe('/');
    expect(within(screen.getByRole('banner')).queryByRole('link', { name: 'Admin' })).toBeNull();
  });

  it('settings replace the main navigation with their own group and a way back to the app', async () => {
    renderAt('/account', 'user');
    await screen.findByRole('heading', { name: 'account page' });

    expect(screen.queryByRole('navigation', { name: 'Main navigation' })).toBeNull();
    const settings = screen.getByRole('navigation', { name: 'Settings' });
    expect(within(settings).getByText('My account')).toBeDefined();
    expect(within(settings).getByRole('link', { name: 'Profile and security' }).getAttribute('href')).toBe('/account');
    expect(within(screen.getByRole('banner')).getByRole('link', { name: 'Back to app' }).getAttribute('href')).toBe('/');
  });

  it('other pages keep the main navigation and show no settings group', async () => {
    renderAt('/', 'user');
    await screen.findByRole('heading', { name: 'home page' });

    expect(screen.getByRole('navigation', { name: 'Main navigation' })).toBeDefined();
    expect(screen.queryByRole('navigation', { name: 'Settings' })).toBeNull();
    expect(screen.queryByRole('link', { name: 'Profile and security' })).toBeNull();
  });

  it('the menu button opens the panel, a link inside and Escape close it again', async () => {
    renderAt('/', 'user');
    await screen.findByRole('heading', { name: 'home page' });

    const toggle = screen.getByRole('button', { name: 'Menu' });
    const panel = document.getElementById(toggle.getAttribute('aria-controls') ?? '');
    expect(panel?.contains(screen.getByRole('link', { name: 'Home' }))).toBe(true);
    expect(toggle.getAttribute('aria-expanded')).toBe('false');

    fireEvent.click(toggle);
    expect(toggle.getAttribute('aria-expanded')).toBe('true');
    fireEvent.click(screen.getByRole('link', { name: 'Playlists' }));
    expect(toggle.getAttribute('aria-expanded')).toBe('false');

    fireEvent.click(toggle);
    fireEvent.keyDown(screen.getByRole('link', { name: 'Home' }), { key: 'Escape' });
    expect(toggle.getAttribute('aria-expanded')).toBe('false');
    expect(document.activeElement).toBe(toggle);
  });
});
