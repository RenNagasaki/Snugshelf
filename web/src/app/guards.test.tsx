import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider, type AnyRouter } from '@tanstack/react-router';
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { ServicesProvider, type AppServices } from './context';
import { RequireAuth, returnTarget } from './guards';

function renderAt(entry: string, state: AuthState) {
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  const services: AppServices = { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test' }), events: {} as unknown as EventHub };
  const root = createRootRoute({ component: Outlet });
  const protectedPage = () => (
    <RequireAuth>
      <p>protected page</p>
    </RequireAuth>
  );
  const home = createRoute({ getParentRoute: () => root, path: '/', component: protectedPage });
  const link = createRoute({ getParentRoute: () => root, path: '/link', component: protectedPage });
  const login = createRoute({ getParentRoute: () => root, path: '/login', component: () => <p>login page</p> });
  const router: AnyRouter = createRouter({ routeTree: root.addChildren([home, link, login]), history: createMemoryHistory({ initialEntries: [entry] }) });
  render(
    <ServicesProvider services={services}>
      <RouterProvider router={router} />
    </ServicesProvider>,
  );
  return router;
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('RequireAuth return target (D138 decision 9)', () => {
  it('sends a signed-out visitor to the sign-in with path and search as redirect', async () => {
    const router = renderAt('/link?code=ABCD-EFGH', { status: 'signedOut', revoked: false });

    expect(await screen.findByText('login page')).toBeDefined();
    expect(router.state.location.pathname).toBe('/login');
    expect(router.state.location.search).toEqual({ redirect: '/link?code=ABCD-EFGH' });
  });

  it('adds no redirect for the home page', async () => {
    const router = renderAt('/', { status: 'signedOut', revoked: false });

    expect(await screen.findByText('login page')).toBeDefined();
    expect(router.state.location.search).toEqual({});
  });

  it('shows the page when signed in', async () => {
    const router = renderAt('/link?code=ABCD-EFGH', { status: 'signedIn', userId: 'u-1', role: 'user', deviceId: 'd-1' });

    expect(await screen.findByText('protected page')).toBeDefined();
    expect(router.state.location.pathname).toBe('/link');
  });
});

describe('returnTarget', () => {
  it.each([
    ['/link?code=ABCD-EFGH', '/link?code=ABCD-EFGH'],
    ['/devices', '/devices'],
    ['/', '/'],
  ])('follows the in-app path %s', (redirect, expected) => {
    expect(returnTarget(redirect)).toBe(expected);
  });

  it.each([['//evil.example'], ['https://evil.example'], ['/\\evil.example'], ['evil.example'], [''], [undefined], [42]])('ignores %s', (redirect) => {
    expect(returnTarget(redirect)).toBeUndefined();
  });
});
