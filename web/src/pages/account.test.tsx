import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { AccountPage } from './account';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const prefs = { audioLang: 'ger', subtitleLang: null, subtitleMode: 'forced', maxQuality: null };
const choice = { mode: 'random', libraryIds: ['lib-a'] };
const me = { id: 'u1', name: 'anna', role: 'user', playbackPrefs: prefs, themeMusic: true, ambientBackdrop: true, homeCarousel: choice };

function renderAccount(
  presentation: { backdropEnabled: boolean; ambientBackdropEnabled: boolean },
  puts: unknown[] = [],
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } }),
) {
  const fetch = async (request: Request) => {
    const path = new URL(request.url).pathname;
    if (request.method === 'GET' && path === '/api/v1/users/me') return json(me);
    if (request.method === 'GET' && path === '/api/v1/playback/presentation')
      return json({ ...presentation, themeMusicEnabled: true, themeVolume: 50, trailerEmbedEnabled: true });
    if (request.method === 'GET' && path === '/api/v1/playback/languages') return json([]);
    if (request.method === 'PUT' && path === '/api/v1/users/me') {
      const body = JSON.parse(await request.text()) as { ambientBackdrop?: boolean };
      puts.push(body);
      return json({ ...me, ambientBackdrop: body.ambientBackdrop ?? me.ambientBackdrop });
    }
    return json({}, 501);
  };
  const state: AuthState = { status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  const services: AppServices = { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events: { subscribe: () => () => undefined } as unknown as EventHub };
  const router = createRouter({ routeTree: createRootRoute({ component: AccountPage }), history: createMemoryHistory({ initialEntries: ['/'] }) });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={client}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
}

const label = 'Background image across the whole app';
const hintOf = (input: HTMLElement) => document.getElementById(input.getAttribute('aria-describedby') ?? '')?.textContent;

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('app-wide backdrop on the account page (D151)', () => {
  it('sends ambientBackdrop together with the current playback preferences', async () => {
    const puts: unknown[] = [];
    renderAccount({ backdropEnabled: true, ambientBackdropEnabled: true }, puts);

    const toggle = await screen.findByLabelText<HTMLInputElement>(label);
    await waitFor(() => {
      expect(hintOf(toggle)).toBe('The image from “On your shelf” stays behind every page.');
    });
    expect(toggle.checked).toBe(true);
    expect(toggle.disabled).toBe(false);
    fireEvent.click(toggle);

    await waitFor(() => {
      expect(puts).toEqual([{ playbackPrefs: prefs, ambientBackdrop: false }]);
    });
    await waitFor(() => {
      expect(screen.getByLabelText<HTMLInputElement>(label).checked).toBe(false);
    });
  });

  it.each([
    ['the background image', { backdropEnabled: false, ambientBackdropEnabled: true }],
    ['the app-wide backdrop', { backdropEnabled: true, ambientBackdropEnabled: false }],
  ])('is disabled with a hint while the server has %s off', async (_name, presentation) => {
    renderAccount(presentation);
    const toggle = await screen.findByLabelText<HTMLInputElement>(label);
    await waitFor(() => {
      expect(toggle.disabled).toBe(true);
    });
    expect(hintOf(toggle)).toBe('Switched off for everyone right now.');
    expect(toggle.checked).toBe(true);
  });
});

describe('carousel choice on the account page (D152)', () => {
  it('keeps the stored carousel choice in the me cache after saving a switch', async () => {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    renderAccount({ backdropEnabled: true, ambientBackdropEnabled: true }, [], client);

    const toggle = await screen.findByLabelText<HTMLInputElement>(label);
    await waitFor(() => {
      expect(toggle.disabled).toBe(false);
    });
    fireEvent.click(toggle);

    await waitFor(() => {
      expect(screen.getByLabelText<HTMLInputElement>(label).checked).toBe(false);
    });
    const cached = client.getQueriesData<{ homeCarousel?: unknown }>({}).find(([, data]) => data !== undefined && typeof data === 'object' && 'homeCarousel' in data);
    expect(cached?.[1]?.homeCarousel).toEqual(choice);
  });
});
