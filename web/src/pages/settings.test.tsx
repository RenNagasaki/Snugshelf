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

const savedView = {
  metadataLanguage: 'en-US', updatedAt: null, backdropEnabled: true, themeMusicEnabled: true, themeVolume: 50, themeDownload: false, featuredLibraryIds: [],
};

function settingsApi(puts: unknown[]) {
  return async (request: Request) => {
    const path = new URL(request.url).pathname;
    if (request.method === 'GET' && path === '/api/v1/server-settings') return json(savedView);
    if (request.method === 'GET' && path === '/api/v1/libraries') return json([{ id: 'lib-a', name: 'Movies', deletingAt: null }, { id: 'lib-b', name: 'Shows', deletingAt: null }]);
    if (request.method === 'PUT' && path === '/api/v1/server-settings') {
      const body = JSON.parse(await request.text()) as typeof savedView;
      puts.push(body);
      return json({ ...body, updatedAt: '2026-11-28T10:00:00Z' });
    }
    return json({}, 501);
  };
}

describe('Server-Einstellungen (D120, D125)', () => {
  it('shows the stored language, saves a new one and points to the metadata refresh', async () => {
    const puts: unknown[] = [];
    renderWith(AdminSettingsPage, settingsApi(puts));

    const select = await screen.findByLabelText<HTMLSelectElement>('Metadata language');
    expect(select.value).toBe('en-US');
    const save = screen.getByRole<HTMLButtonElement>('button', { name: 'Save' });
    expect(save.disabled).toBe(true);

    fireEvent.change(select, { target: { value: 'de-DE' } });
    fireEvent.click(save);

    await waitFor(() => {
      expect(puts).toEqual([{ metadataLanguage: 'de-DE', backdropEnabled: true, themeMusicEnabled: true, themeVolume: 50, themeDownload: false, featuredLibraryIds: [] }]);
    });
    expect(await screen.findByRole('status')).toHaveProperty('textContent', 'Saved. Existing metadata changes after “Refresh metadata” on the libraries page.');
    expect(screen.getByLabelText<HTMLSelectElement>('Metadata language').value).toBe('de-DE');
  });

  it('saves background, theme music, volume, download and the libraries of the carousel', async () => {
    const puts: unknown[] = [];
    renderWith(AdminSettingsPage, settingsApi(puts));

    fireEvent.click(await screen.findByLabelText('Blurred background image on item pages and the home page'));
    fireEvent.change(screen.getByLabelText('Theme music volume: 50 %'), { target: { value: '30' } });
    fireEvent.click(screen.getByLabelText('Download theme music for shows automatically'));
    fireEvent.click(await screen.findByLabelText('Shows'));
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    await waitFor(() => {
      expect(puts).toEqual([
        { metadataLanguage: 'en-US', backdropEnabled: false, themeMusicEnabled: true, themeVolume: 30, themeDownload: true, featuredLibraryIds: ['lib-b'] },
      ]);
    });
    expect(await screen.findByRole('status')).toHaveProperty('textContent', 'Saved.');
  });

  it('offers no clips library for the carousel', async () => {
    const libraries = [{ id: 'lib-a', name: 'Movies', type: 'movies', deletingAt: null }, { id: 'lib-c', name: 'Filler', type: 'clips', deletingAt: null }];
    const api = settingsApi([]);
    renderWith(AdminSettingsPage, (request) =>
      new URL(request.url).pathname === '/api/v1/libraries' ? Promise.resolve(json(libraries)) : api(request),
    );
    expect(await screen.findByLabelText('Movies')).toBeDefined();
    expect(screen.queryByLabelText('Filler')).toBeNull();
  });

  it('disables the volume while theme music is off', async () => {
    renderWith(AdminSettingsPage, settingsApi([]));
    fireEvent.click(await screen.findByLabelText('Play theme music on movie and show pages'));
    expect(screen.getByLabelText<HTMLInputElement>('Theme music volume: 50 %').disabled).toBe(true);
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
