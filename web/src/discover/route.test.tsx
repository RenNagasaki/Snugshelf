import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRouter, RouterProvider } from '@tanstack/react-router';
import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { collectSlots } from '../item/slots';
import { rootRoute } from '../routes/root';
import { routes } from '../routes/discover';
import { json, me, problem, titleView } from '../requests/testHarness';
import type { DiscoverDetails } from './discover';

const details: DiscoverDetails = {
  kind: 'movie', catalogueId: 'tmdb:603', title: 'The Matrix', originalTitle: null, year: 1999, tagline: null, overview: null, genres: [],
  runtimeMinutes: null, contentRating: null, ageRating: null, rating: null, voteCount: 0, posterUrl: null, backdropUrl: null, gallery: [],
  trailers: [], cast: [], crew: [], itemId: null, watchlist: false, availability: { standard: { state: 'none' }, uhd: { state: 'none' } },
};

const answers: Record<string, unknown> = {
  '/api/v1/discover/movie/tmdb%3A603/details': details,
  '/api/v1/discover/movie/tmdb%3A603': titleView(),
  '/api/v1/users/me': me(),
  '/api/v1/playback/presentation': { backdropEnabled: false, themeMusicEnabled: false, themeVolume: 0, trailerEmbedEnabled: false },
};

/** Renders the real Discover routes at `path`; returns the paths the page asked the API for. */
function renderAt(path: string): string[] {
  const paths: string[] = [];
  const fetch = (request: Request) => {
    const url = new URL(request.url);
    paths.push(url.pathname);
    const body = answers[url.pathname];
    return Promise.resolve(body === undefined ? problem(404, 'discover.not_found') : json(body));
  };
  const state: AuthState = { status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  const services: AppServices = {
    baseUrl: '/base', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events: { subscribe: () => () => undefined } as unknown as EventHub,
  };
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const router = createRouter({
    routeTree: rootRoute.addChildren([...routes]),
    history: createMemoryHistory({ initialEntries: [path] }),
    context: { nav: [], slots: collectSlots([]), queryClient, services },
  });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={queryClient}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return paths;
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('Discover detail route /discover/$kind/$catalogueId (D166)', () => {
  it.each(['/discover/movie/tmdb:603', '/discover/movie/tmdb%3A603'])('loads %s as the title tmdb:603', async (path) => {
    const paths = renderAt(path);

    expect(await screen.findByRole('heading', { level: 2, name: 'The Matrix' })).toBeDefined();
    expect(paths.filter((p) => p.startsWith('/api/v1/discover/'))).toContain('/api/v1/discover/movie/tmdb%3A603/details');
    const titlePaths = paths.filter((p) => p.startsWith('/api/v1/discover/') && p !== '/api/v1/discover/lists');
    expect(titlePaths.filter((p) => !p.startsWith('/api/v1/discover/movie/tmdb%3A603'))).toEqual([]);
  });
});
