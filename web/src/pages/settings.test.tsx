import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import type { components } from '../api/schema.gen';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { CandidatePoster } from './metadata';
import { AdminSettingsPage } from './settings';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function renderWith(component: () => ReactNode, fetch: (request: Request) => Promise<Response> = () => Promise.resolve(json({}, 501))) {
  const state: AuthState = { status: 'signedIn', userId: 'admin-1', role: 'admin', deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  const services: AppServices = { baseUrl: '/base', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events: {} as unknown as EventHub };
  const root = createRootRoute({ component });
  const router = createRouter({ routeTree: root, history: createMemoryHistory({ initialEntries: ['/'] }) });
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

describe('Server-Einstellungen (D120)', () => {
  it('shows the stored language, saves a new one and points to the metadata refresh', async () => {
    const puts: unknown[] = [];
    renderWith(AdminSettingsPage, async (request) => {
      const path = new URL(request.url).pathname;
      if (request.method === 'GET' && path === '/api/v1/server-settings') return json({ metadataLanguage: 'en-US', updatedAt: null });
      if (request.method === 'PUT' && path === '/api/v1/server-settings') {
        const body = JSON.parse(await request.text()) as { metadataLanguage: string };
        puts.push(body);
        return json({ ...body, updatedAt: '2026-11-28T10:00:00Z' });
      }
      return json({}, 501);
    });

    const select = await screen.findByLabelText<HTMLSelectElement>('Metadata language');
    expect(select.value).toBe('en-US');
    const save = screen.getByRole<HTMLButtonElement>('button', { name: 'Save' });
    expect(save.disabled).toBe(true);

    fireEvent.change(select, { target: { value: 'de-DE' } });
    fireEvent.click(save);

    await waitFor(() => { expect(puts).toEqual([{ metadataLanguage: 'de-DE' }]); });
    expect(await screen.findByRole('status')).toHaveProperty('textContent', 'Saved. Existing metadata changes after “Refresh metadata” on the libraries page.');
    expect(screen.getByLabelText<HTMLSelectElement>('Metadata language').value).toBe('de-DE');
  });
});

type MatchCandidate = components['schemas']['MatchCandidate'];

const candidate = (posterUrl: string | null): MatchCandidate =>
  ({ provider: 'tmdb', id: '603', title: 'The Matrix', originalTitle: null, year: 1999, overview: null, posterUrl });

describe('Poster der Fix-Match-Kandidaten (D120)', () => {
  it('loads the poster from Snugshelf below the base URL', async () => {
    renderWith(() => <CandidatePoster candidate={candidate('api/v1/images/tmdb/p.jpg?st=abc')} />);

    const image = await screen.findByRole<HTMLImageElement>('img', { name: 'Poster of The Matrix' });
    expect(image.getAttribute('src')).toBe('/base/api/v1/images/tmdb/p.jpg?st=abc');
  });

  it('shows a placeholder without a poster or when it fails to load', async () => {
    renderWith(() => <CandidatePoster candidate={candidate(null)} />);
    expect(await screen.findByRole('img', { name: 'No poster' })).toBeDefined();
    cleanup();

    renderWith(() => <CandidatePoster candidate={candidate('api/v1/images/tmdb/p.jpg?st=abc')} />);
    fireEvent.error(await screen.findByRole('img', { name: 'Poster of The Matrix' }));
    expect(await screen.findByRole('img', { name: 'No poster' })).toBeDefined();
  });
});
