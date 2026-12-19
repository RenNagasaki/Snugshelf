import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { cleanup, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { MyRequestsLink } from './requests';

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });

function renderLink(isGuest: boolean) {
  const fetch = () => Promise.resolve(json({ id: 'u1', name: 'Ada', isGuest }));
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events: {} as unknown as EventHub };
  const root = createRootRoute({ component: () => <nav aria-label="Settings"><MyRequestsLink /></nav> });
  const router = createRouter({ routeTree: root, history: createMemoryHistory({ initialEntries: ['/'] }) });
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
});

describe('My requests in the settings sidebar (D150)', () => {
  it('links /requests for a user', async () => {
    renderLink(false);
    expect((await screen.findByRole('link', { name: 'My requests' })).getAttribute('href')).toBe('/requests');
  });

  it('shows nothing to a guest', async () => {
    const client = renderLink(true);
    await waitFor(() => {
      expect(client.getQueryData<{ isGuest: boolean }>(['users', 'me'])?.isGuest).toBe(true);
    });
    expect(screen.getByRole('navigation', { name: 'Settings' })).toBeDefined();
    expect(screen.queryByRole('link', { name: 'My requests' })).toBeNull();
  });
});
