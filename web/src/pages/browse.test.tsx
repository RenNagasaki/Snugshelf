import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { cleanup, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { BrowseHomePage } from './browse';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function renderHome(libraries: unknown[]) {
  const fetch = (request: Request) => {
    const path = new URL(request.url).pathname;
    if (path === '/api/v1/libraries') return Promise.resolve(json(libraries));
    if (path === '/api/v1/users/me') return Promise.resolve(json({ id: 'u1', name: 'anna' }));
    if (path === '/api/v1/home') return Promise.resolve(json({ hubs: [] }));
    return Promise.resolve(json({}, 501));
  };
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
  const root = createRootRoute({ component: BrowseHomePage });
  const router = createRouter({ routeTree: root, history: createMemoryHistory({ initialEntries: ['/'] }) });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={client}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return client;
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
  localStorage.clear();
});

describe('home page with clips libraries', () => {
  it('with only a clips library, says that no libraries are set up', async () => {
    renderHome([{ id: 'lib-c', name: 'Filler', type: 'clips', deletingAt: null }]);
    expect(await screen.findByText('No libraries set up yet.')).toBeDefined();
  });

  it('with a movies library, does not', async () => {
    const client = renderHome([
      { id: 'lib-c', name: 'Filler', type: 'clips', deletingAt: null },
      { id: 'lib-m', name: 'Movies', type: 'movies', deletingAt: null },
    ]);
    await waitFor(() => { expect(client.getQueryState(['libraries'])?.status).toBe('success'); });
    expect(await screen.findByText('Welcome, anna')).toBeDefined();
    expect(screen.queryByText('No libraries set up yet.')).toBeNull();
  });
});
