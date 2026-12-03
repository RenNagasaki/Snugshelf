import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider, type AnyRouter } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { routes } from '../routes/auth';
import { LoginPage } from './auth';

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });

/** Session fake: `login` signs in and notifies like `AuthSession`; records the credentials. */
function fakeSession() {
  let state: AuthState = { status: 'signedOut', revoked: false };
  const listeners = new Set<() => void>();
  const logins: [string, string][] = [];
  const session = {
    subscribe: (listener: () => void) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    getState: () => state,
    login: (username: string, password: string) => {
      logins.push([username, password]);
      state = { status: 'signedIn', userId: 'u-1', role: 'user', deviceId: 'd-1' };
      for (const listener of listeners) listener();
      return Promise.resolve();
    },
  };
  return { session: session as unknown as AuthSession, logins };
}

const loginSearch = routes[0].options.validateSearch as (search: Record<string, unknown>) => { reset?: boolean; redirect?: string };

/** The real `validateSearch` of `/login`, the page under a test root next to the targets it may return to. */
function renderLogin(entry: string) {
  const { session, logins } = fakeSession();
  const fetch = (request: Request) =>
    Promise.resolve(
      new URL(request.url).pathname === '/api/v1/system/info'
        ? json({ version: '1', minClientVersion: '1', license: 'AGPL-3.0', sourceUrl: '', setupRequired: false, stallSeconds: 10 })
        : new Response(null, { status: 501 }),
    );
  const services: AppServices = { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events: {} as unknown as EventHub };
  const root = createRootRoute({ component: Outlet });
  const login = createRoute({
    getParentRoute: () => root,
    path: '/login',
    validateSearch: loginSearch,
    component: function Login() {
      const { redirect } = login.useSearch();
      return <LoginPage {...(redirect === undefined ? {} : { redirect })} />;
    },
  });
  const home = createRoute({ getParentRoute: () => root, path: '/', component: () => <p>home page</p> });
  const link = createRoute({ getParentRoute: () => root, path: '/link', component: () => <p>link page</p> });
  const router: AnyRouter = createRouter({ routeTree: root.addChildren([home, link, login]), history: createMemoryHistory({ initialEntries: [entry] }) });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return { router, logins };
}

async function signIn() {
  fireEvent.change(await screen.findByLabelText('User name'), { target: { value: 'alice' } });
  fireEvent.change(screen.getByLabelText('Password'), { target: { value: 'secret-password' } });
  fireEvent.click(screen.getByRole('button', { name: 'Sign in' }));
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('sign-in return target (D138 decision 9)', () => {
  it('returns to the page that required the sign-in, with its search', async () => {
    const { router, logins } = renderLogin(`/login?redirect=${encodeURIComponent('/link?code=ABCD-EFGH')}`);

    await signIn();

    expect(await screen.findByText('link page')).toBeDefined();
    expect(logins).toEqual([['alice', 'secret-password']]);
    expect(router.state.location.pathname).toBe('/link');
    expect(router.state.location.search).toEqual({ code: 'ABCD-EFGH' });
  });

  it.each([['//evil.example'], ['https://evil.example'], ['/\\evil.example']])('ignores the redirect %s and goes home', async (redirect) => {
    const { router } = renderLogin(`/login?redirect=${encodeURIComponent(redirect)}`);

    await signIn();

    expect(await screen.findByText('home page')).toBeDefined();
    expect(router.state.location.pathname).toBe('/');
    expect(router.state.location.search).toEqual({});
  });

  it('drops an unsafe redirect already in the search of /login', () => {
    expect(loginSearch({ redirect: '//evil.example' })).toEqual({});
    expect(loginSearch({ redirect: '/\\evil.example', reset: true })).toEqual({ reset: true });
    expect(loginSearch({ redirect: '/devices' })).toEqual({ redirect: '/devices' });
  });

  it('goes home without a redirect', async () => {
    const { router } = renderLogin('/login');

    await signIn();

    expect(await screen.findByText('home page')).toBeDefined();
    expect(router.state.location.pathname).toBe('/');
  });
});
