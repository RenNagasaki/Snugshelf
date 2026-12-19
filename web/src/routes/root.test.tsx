import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRoute, createRouter, Link, RouterProvider } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { noSlots } from '../item/slots';
import { iconPaths } from '../ui/icons';
import { PageBackdrop, resetPageBackdropForTests } from '../ui/PageBackdrop';
import { rootRoute, type NavEntry } from './root';

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });

const presentation = { backdropEnabled: true, ambientBackdropEnabled: true, themeMusicEnabled: false, themeVolume: 0, trailerEmbedEnabled: false };

function services(role: 'admin' | 'user' | 'signedOut'): AppServices & { signIn(): void } {
  let state: AuthState = role === 'signedOut' ? { status: 'signedOut', revoked: false } : { status: 'signedIn', userId: 'u1', role, deviceId: 'd1' };
  const listeners = new Set<() => void>();
  const session = {
    subscribe: (listener: () => void) => (listeners.add(listener), () => listeners.delete(listener)),
    getState: () => state,
  } as unknown as AuthSession;
  const bodies: Record<string, unknown> = {
    '/api/v1/users/me': { name: 'Ada Admin' },
    '/api/v1/playback/presentation': presentation,
  };
  const fetch = (request: Request) => Promise.resolve(json(bodies[new URL(request.url).pathname] ?? {}));
  return {
    baseUrl: '',
    session,
    api: createApiClient({ baseUrl: 'http://test', fetch }),
    events: { subscribe: () => () => undefined } as unknown as EventHub,
    signIn: () => {
      state = { status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd1' };
      for (const listener of listeners) listener();
    },
  };
}

const mainLink = (order: number, key: string, label: string): NavEntry => ({
  order,
  group: 'main',
  visible: 'signedIn',
  useLinks: () => [{ key, label, link: <Link to="/">{label}</Link> }],
});

const nav: readonly NavEntry[] = [
  mainLink(5, 'home', 'Home'),
  mainLink(10, 'library:m', 'Movies'),
  mainLink(22, 'playlists', 'Playlists'),
  { order: 10, group: 'account', visible: 'signedIn', Link: () => <Link to="/">Account</Link> },
  { order: 90, group: 'account', visible: 'always', Link: () => <Link to="/">About</Link> },
  { order: 10, group: 'admin', visible: 'admin', Link: () => <Link to="/admin">Dashboard</Link> },
  { order: 20, group: 'admin', visible: 'admin', Link: () => <Link to="/admin/users">Users</Link> },
  { order: 10, group: 'settings', visible: 'signedIn', paths: ['/account'], Link: () => <Link to="/account">Profile and security</Link> },
  { order: 20, group: 'settings', visible: 'signedIn', paths: ['/devices'], Link: () => <Link to="/devices">Devices</Link> },
  { order: 30, group: 'settings', visible: 'signedIn', paths: ['/requests'], Link: () => <Link to="/requests">My requests</Link> },
];

function renderAt(path: string, role: 'admin' | 'user' | 'signedOut', known: { presentation?: boolean } = {}) {
  const home = createRoute({ getParentRoute: () => rootRoute, path: '/', component: () => <h2>home page</h2> });
  const dashboard = createRoute({ getParentRoute: () => rootRoute, path: '/admin', component: () => <h2>dashboard page</h2> });
  const users = createRoute({ getParentRoute: () => rootRoute, path: '/admin/users', component: () => <h2>users page</h2> });
  const account = createRoute({ getParentRoute: () => rootRoute, path: '/account', component: () => <h2>account page</h2> });
  const devices = createRoute({ getParentRoute: () => rootRoute, path: '/devices', component: () => <h2>devices page</h2> });
  const requests = createRoute({ getParentRoute: () => rootRoute, path: '/requests', component: () => <h2>requests page</h2> });
  const linkPage = createRoute({ getParentRoute: () => rootRoute, path: '/link', component: () => <h2>link page</h2> });
  const withBackdrop = (name: string) => () => (
    <>
      <PageBackdrop image={{ id: `img-${name}`, kind: 'backdrop', url: `/api/v1/images/${name}`, blurHash: null }} />
      <h2>{name} page</h2>
    </>
  );
  const item = createRoute({ getParentRoute: () => rootRoute, path: '/item/$id', component: withBackdrop('item') });
  const player = createRoute({ getParentRoute: () => rootRoute, path: '/play/$id', component: withBackdrop('player') });
  const live = createRoute({ getParentRoute: () => rootRoute, path: '/livetv/$id', component: withBackdrop('live') });
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  if (known.presentation === true) queryClient.setQueryData(['playback', 'presentation'], presentation);
  const appServices = services(role);
  const router = createRouter({
    routeTree: rootRoute.addChildren([home, dashboard, users, account, devices, requests, linkPage, item, player, live]),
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
  return appServices;
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
  resetPageBackdropForTests();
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
  it('shows one flat list under the heading Shelves, account links and Admin sit at the bottom', async () => {
    renderAt('/', 'admin');
    await screen.findByRole('heading', { name: 'home page' });

    const nav = screen.getByRole('navigation', { name: 'Main navigation' });
    expect(within(nav).getAllByRole('link').map((a) => a.textContent)).toEqual(['Home', 'Movies', 'Playlists']);
    expect(within(nav).getAllByText('Shelves').map((p) => p.className)).toEqual(['eyebrow sidebar-label']);
    expect(within(nav).queryByText('My media')).toBeNull();
    expect(within(nav).queryByText('Devices')).toBeNull();
    expect(within(nav).getByRole('button', { name: 'Customize sidebar' })).toBeDefined();
    const banner = screen.getByRole('banner');
    expect(within(banner).getByRole('link', { name: 'Account' })).toBeDefined();
    expect(within(nav).queryByRole('link', { name: 'Account' })).toBeNull();
  });

  it.each([
    ['user', '/', ['Account', 'About']],
    ['admin', '/', ['Account', 'Admin', 'About']],
    ['admin', '/admin/users', ['Account', 'About']],
  ] as const)('the foot of the sidebar for a %s on %s ends with About', async (role, path, expected) => {
    renderAt(path, role);
    await screen.findByRole('heading', { name: path === '/' ? 'home page' : 'users page' });
    const foot = screen.getByRole('banner').querySelector<HTMLElement>('.sidebar-foot');
    if (foot === null) throw new Error('no sidebar foot');
    expect(within(foot).getAllByRole('link').map((a) => a.textContent)).toEqual(expected);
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

  it.each([
    ['/devices', 'devices page'],
    ['/requests', 'requests page'],
  ])('%s shows the settings sidebar with Devices and My requests', async (path, heading) => {
    renderAt(path, 'user');
    await screen.findByRole('heading', { name: heading });

    expect(screen.queryByRole('navigation', { name: 'Main navigation' })).toBeNull();
    const settings = screen.getByRole('navigation', { name: 'Settings' });
    expect(within(settings).getAllByRole('link').map((a) => a.textContent)).toEqual(['Profile and security', 'Devices', 'My requests']);
  });

  it('a page without a declared path, such as /link, keeps the main navigation', async () => {
    renderAt('/link', 'user');
    await screen.findByRole('heading', { name: 'link page' });

    expect(screen.getByRole('navigation', { name: 'Main navigation' })).toBeDefined();
    expect(screen.queryByRole('navigation', { name: 'Settings' })).toBeNull();
  });

  it('signing in fills the empty navigation without a React error', async () => {
    const errors = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const appServices = renderAt('/', 'signedOut');
    await screen.findByRole('heading', { name: 'home page' });
    expect(within(screen.getByRole('navigation', { name: 'Main navigation' })).queryAllByRole('link')).toEqual([]);

    act(() => {
      appServices.signIn();
    });

    await waitFor(() => {
      expect(within(screen.getByRole('navigation', { name: 'Main navigation' })).getAllByRole('link').map((a) => a.textContent)).toEqual(['Home', 'Movies', 'Playlists']);
    });
    expect(errors).not.toHaveBeenCalled();
    errors.mockRestore();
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
    expect([toggle.className, toggle.textContent, toggle.getAttribute('data-tip'), toggle.getAttribute('data-tip-pos'), toggle.querySelector('path')?.getAttribute('d')]).toEqual([
      'icon-button sidebar-toggle',
      '',
      'Menu',
      'below',
      iconPaths.menu,
    ]);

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

describe('backdrop on player routes (D151)', () => {
  it('a detail page paints its backdrop and marks the document', async () => {
    renderAt('/item/i1', 'user');
    await screen.findByRole('heading', { name: 'item page' });
    await waitFor(() => {
      expect(document.querySelector('.page-backdrop img')?.getAttribute('src')).toContain('/api/v1/images/item');
    });
    expect(document.documentElement.hasAttribute('data-backdrop')).toBe(true);
  });

  it.each([
    ['/play/i1', 'player page'],
    ['/livetv/c1', 'live page'],
  ])('%s paints none, even with a registration', async (path, heading) => {
    renderAt(path, 'user', { presentation: true });
    await screen.findByRole('heading', { name: heading });
    expect(document.querySelector('.page-backdrop')).toBeNull();
    expect(document.documentElement.hasAttribute('data-backdrop')).toBe(false);
  });
});
