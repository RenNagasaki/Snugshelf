import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { cleanup, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { collectSlots } from '../item/slots';
import * as account from '../routes/account';
import * as browse from '../routes/browse';
import * as devices from '../routes/devices';
import { rootRoute } from '../routes/root';
import { withLibraryTypes } from '../ui/testLibraryTypes';

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });

const nav = [...account.nav, ...browse.nav, ...devices.nav].sort((a, b) => a.order - b.order);

function renderAt(path: string, sidebarOrder: readonly string[] | null) {
  const state: AuthState = { status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  const bodies: Record<string, unknown> = {
    '/api/v1/users/me': { id: 'u1', name: 'Anna', sidebarOrder },
    '/api/v1/libraries': [{ id: 'm', name: 'Movies', type: 'movies', deletingAt: null }],
  };
  const fetch = (request: Request) => Promise.resolve(json(bodies[new URL(request.url).pathname] ?? {}));
  const services: AppServices = { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryTypes(fetch) }), events: { subscribe: () => () => undefined } as unknown as EventHub };
  const home = createRoute({ getParentRoute: () => rootRoute, path: '/', component: () => <h2>home page</h2> });
  const sections = createRoute({ getParentRoute: () => rootRoute, path: '/sections', component: () => <h2>sections page</h2> });
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const router = createRouter({
    routeTree: rootRoute.addChildren([home, sections]),
    history: createMemoryHistory({ initialEntries: [path] }),
    context: { nav, slots: collectSlots([account.slots, browse.slots, devices.slots]), queryClient, services },
  });
  render(
    <ServicesProvider services={services}>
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
  localStorage.clear();
});

describe('sections in the settings navigation', () => {
  it('declares sections in the settings group at order 15 on /sections and nothing for the header', () => {
    expect(browse.nav.filter((e) => e.group === 'settings').map((e) => ({ order: e.order, paths: 'paths' in e ? e.paths : undefined }))).toEqual([
      { order: 15, paths: ['/sections'] },
    ]);
    expect(collectSlots([browse.slots]).header).toEqual([]);
  });

  it('keeps sections out of the main navigation and the header, also with a stored order that names it', async () => {
    renderAt('/', ['sections', 'home']);
    await screen.findByRole('heading', { name: 'home page' });
    const main = screen.getByRole('navigation', { name: 'Main navigation' });
    await waitFor(() => {
      expect(within(main).getAllByRole('link').map((a) => a.textContent)).toEqual(['For you', 'Movies']);
    });
    expect(screen.queryByRole('link', { name: 'Sections' })).toBeNull();
    expect(screen.queryByRole('link', { name: 'Rearrange shelf' })).toBeNull();
    expect(screen.queryByRole('navigation', { name: 'Settings' })).toBeNull();
  });

  it('shows the settings navigation on /sections with sections between my account and devices', async () => {
    renderAt('/sections', null);
    await screen.findByRole('heading', { name: 'sections page' });
    const settings = screen.getByRole('navigation', { name: 'Settings' });
    const links = within(settings).getAllByRole('link');
    const sectionsAt = links.findIndex((a) => a.textContent === 'Sections');
    const devicesAt = links.findIndex((a) => a.textContent === 'Devices');
    expect(links[sectionsAt]?.getAttribute('href')).toBe('/sections');
    expect(links[sectionsAt]?.getAttribute('aria-current')).toBe('page');
    expect(devicesAt).toBe(sectionsAt + 1);
    expect(links.slice(0, sectionsAt).map((a) => a.getAttribute('href'))).toContain('/keeps');
    expect(screen.queryByRole('navigation', { name: 'Main navigation' })).toBeNull();
  });
});
