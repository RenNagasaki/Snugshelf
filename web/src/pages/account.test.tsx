import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import i18n from 'i18next';
import { initI18n } from '../i18n';
import { bindUserLanguage } from '../i18n/userLanguage';
import { bindThemeLanguageEvents } from '../account/themeLanguage';
import type { ServerEvent } from '../events/sse';
import { itemKeys } from '../ui/items';
import { AccountPage } from './account';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const prefs = { audioLang: 'ger', subtitleLang: null, subtitleMode: 'forced', maxQuality: null };
const choice = { mode: 'random', libraryIds: ['lib-a'] };
const me = {
  id: 'u1',
  name: 'anna',
  role: 'user',
  playbackPrefs: prefs,
  themeMusic: true,
  ambientBackdrop: true,
  homeCarousel: choice,
  language: null,
  effectiveLanguage: 'en',
};

interface Options {
  readonly me?: Partial<typeof me> & { themeOwnLanguage?: boolean };
  readonly themeLanguageFails?: boolean;
  readonly events?: EventHub;
}

function renderAccount(
  presentation: { backdropEnabled: boolean; ambientBackdropEnabled: boolean },
  puts: unknown[] = [],
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } }),
  options: Options = {},
) {
  const user = { ...me, ...options.me };
  const fetch = async (request: Request) => {
    const path = new URL(request.url).pathname;
    if (request.method === 'GET' && path === '/api/v1/users/me') return json(user);
    if (request.method === 'PUT' && path === '/api/v1/users/me/theme-language') {
      const body = JSON.parse(await request.text()) as { ownLanguage: boolean };
      puts.push(body);
      if (options.themeLanguageFails === true) return json({ type: 'about:blank', status: 400, code: 'request.invalid', title: 'Invalid' }, 400);
      return json({ ownLanguage: body.ownLanguage });
    }
    if (request.method === 'GET' && path === '/api/v1/playback/presentation')
      return json({ ...presentation, themeMusicEnabled: true, themeVolume: 50, trailerEmbedEnabled: true });
    if (request.method === 'GET' && path === '/api/v1/playback/languages') return json([]);
    if (request.method === 'PUT' && path === '/api/v1/users/me/language') {
      const body = JSON.parse(await request.text()) as { language: string | null };
      puts.push(body);
      if (body.language === 'en') return json({ type: 'about:blank', status: 400, code: 'request.invalid', title: 'Invalid' }, 400);
      return json({ language: body.language, effectiveLanguage: body.language ?? 'en' });
    }
    if (request.method === 'PUT' && path === '/api/v1/users/me') {
      const body = JSON.parse(await request.text()) as { ambientBackdrop?: boolean };
      puts.push(body);
      return json({ ...me, ambientBackdrop: body.ambientBackdrop ?? me.ambientBackdrop });
    }
    return json({}, 501);
  };
  const state: AuthState = { status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  const events = options.events ?? ({ subscribe: () => () => undefined } as unknown as EventHub);
  const services: AppServices = { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
  const router = createRouter({ routeTree: createRootRoute({ component: AccountPage }), history: createMemoryHistory({ initialEntries: ['/'] }) });
  const stop = bindUserLanguage({ i18n, client, api: services.api, session, events: services.events, preferred: ['en'], root: { lang: 'en' } });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={client}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return { stop };
}

const label = 'Background image across the whole app';
const hintOf = (input: HTMLElement) => document.getElementById(input.getAttribute('aria-describedby') ?? '')?.textContent;

beforeAll(async () => {
  await initI18n(['en']);
});

const bindings: (() => void)[] = [];

afterEach(async () => {
  cleanup();
  for (const stop of bindings.splice(0)) stop();
  await i18n.changeLanguage('en');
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

describe('user language on the account page (D162)', () => {
  it('shows the server default, saves Deutsch and switches the page at once', async () => {
    const puts: unknown[] = [];
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    bindings.push(renderAccount({ backdropEnabled: true, ambientBackdropEnabled: true }, puts, client).stop);

    const select = await screen.findByRole<HTMLSelectElement>('combobox', { name: 'Language' });
    expect(select.value).toBe('');
    expect([...select.options].map((o) => [o.value, o.text])).toEqual([
      ['', 'Server default'],
      ['de', 'Deutsch'],
      ['en', 'English'],
    ]);
    fireEvent.change(select, { target: { value: 'de' } });

    await waitFor(() => {
      expect(puts).toEqual([{ language: 'de' }]);
    });
    const german = await screen.findByRole<HTMLSelectElement>('combobox', { name: 'Sprache' });
    expect(german.value).toBe('de');
    expect(i18n.language).toBe('de');
    expect(client.getQueryData(['users', 'me'])).toMatchObject({ language: 'de', effectiveLanguage: 'de' });

    fireEvent.change(german, { target: { value: '' } });
    await waitFor(() => {
      expect(puts).toEqual([{ language: 'de' }, { language: null }]);
    });
    expect((await screen.findByRole<HTMLSelectElement>('combobox', { name: 'Language' })).value).toBe('');
    expect(i18n.language).toBe('en');
  });

  it('keeps the stored language and shows the error when saving fails', async () => {
    const puts: unknown[] = [];
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    bindings.push(renderAccount({ backdropEnabled: true, ambientBackdropEnabled: true }, puts, client).stop);

    const select = await screen.findByRole<HTMLSelectElement>('combobox', { name: 'Language' });
    fireEvent.change(select, { target: { value: 'en' } });

    await waitFor(() => {
      expect(puts).toEqual([{ language: 'en' }]);
    });
    await waitFor(() => {
      expect(screen.getByRole<HTMLSelectElement>('combobox', { name: 'Language' }).disabled).toBe(false);
    });
    expect(screen.getByRole<HTMLSelectElement>('combobox', { name: 'Language' }).value).toBe('');
    expect(client.getQueryData(['users', 'me'])).toMatchObject({ language: null, effectiveLanguage: 'en' });
    expect(i18n.language).toBe('en');
    const card = screen.getByRole('combobox', { name: 'Language' }).closest('.card');
    expect(card?.querySelector('[role="alert"]')?.textContent).toBe('The request is not valid.');
  });
});

describe('theme option on the account page (D162)', () => {
  const ownLanguage = 'Prefer theme music in my language';
  const detail = itemKeys.detail('show-1');
  const withDetail = () => {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    client.setQueryData(detail, { id: 'show-1', themeUrl: 'api/v1/items/show-1/theme?st=a&v=t1-1' });
    return client;
  };

  it('sits under the theme music switch with its hint and is disabled while theme music is off', async () => {
    renderAccount({ backdropEnabled: true, ambientBackdropEnabled: true }, [], undefined, { me: { themeMusic: false, themeOwnLanguage: true } });

    const toggle = await screen.findByLabelText<HTMLInputElement>(ownLanguage);
    expect(toggle.disabled).toBe(true);
    expect(toggle.checked).toBe(true);
    expect(hintOf(toggle)).toBe('On: the version in your language first, if there is one. Off: the original language first.');
    const card = toggle.closest('.card');
    expect(card?.querySelector('h3')?.textContent).toBe('Theme music');
    const switches = [...(card?.querySelectorAll<HTMLInputElement>('input[role="switch"]') ?? [])];
    expect(switches.map((s) => document.getElementById(s.getAttribute('aria-labelledby') ?? '')?.textContent)).toEqual([
      'Play theme music quietly on movie and show pages',
      ownLanguage,
    ]);
  });

  it('sends ownLanguage, stores the answer and refetches the item queries', async () => {
    const puts: unknown[] = [];
    const client = withDetail();
    renderAccount({ backdropEnabled: true, ambientBackdropEnabled: true }, puts, client, { me: { themeOwnLanguage: false } });

    const toggle = await screen.findByLabelText<HTMLInputElement>(ownLanguage);
    expect(toggle.disabled).toBe(false);
    expect(toggle.checked).toBe(false);
    expect(client.getQueryState(detail)?.isInvalidated).toBe(false);
    fireEvent.click(toggle);

    await waitFor(() => {
      expect(screen.getByLabelText<HTMLInputElement>(ownLanguage).disabled).toBe(false);
    });
    expect(puts).toEqual([{ ownLanguage: true }]);
    expect(screen.getByLabelText<HTMLInputElement>(ownLanguage).checked).toBe(true);
    expect(client.getQueryData(['users', 'me'])).toMatchObject({ themeOwnLanguage: true });
    expect(client.getQueryState(detail)?.isInvalidated).toBe(true);
  });

  it('shows the error and turns the switch back when saving fails', async () => {
    const puts: unknown[] = [];
    const client = withDetail();
    renderAccount({ backdropEnabled: true, ambientBackdropEnabled: true }, puts, client, { me: { themeOwnLanguage: false }, themeLanguageFails: true });

    fireEvent.click(await screen.findByLabelText<HTMLInputElement>(ownLanguage));

    await waitFor(() => {
      expect(screen.getByLabelText<HTMLInputElement>(ownLanguage).disabled).toBe(false);
    });
    expect(puts).toEqual([{ ownLanguage: true }]);
    const toggle = screen.getByLabelText<HTMLInputElement>(ownLanguage);
    expect(toggle.checked).toBe(false);
    expect(toggle.closest('.card')?.querySelector('[role="alert"]')?.textContent).toBe('The request is not valid.');
    expect(client.getQueryData(['users', 'me'])).toMatchObject({ themeOwnLanguage: false });
    expect(client.getQueryState(detail)?.isInvalidated).toBe(false);
  });

  it('follows the theme-language event of another device and refetches the item queries', async () => {
    const listeners = new Set<(event: ServerEvent) => void>();
    const events = {
      subscribe: (listener: (event: ServerEvent) => void) => {
        listeners.add(listener);
        return () => listeners.delete(listener);
      },
    } as unknown as EventHub;
    const client = withDetail();
    bindings.push(bindThemeLanguageEvents(events, client));
    renderAccount({ backdropEnabled: true, ambientBackdropEnabled: true }, [], client, { me: { themeOwnLanguage: false }, events });

    const toggle = await screen.findByLabelText<HTMLInputElement>(ownLanguage);
    expect(toggle.checked).toBe(false);
    act(() => {
      for (const listener of listeners) listener({ id: '1', type: 'theme-language', data: '{"ownLanguage":true}' });
    });

    await waitFor(() => {
      expect(screen.getByLabelText<HTMLInputElement>(ownLanguage).checked).toBe(true);
    });
    expect(client.getQueryState(detail)?.isInvalidated).toBe(true);
  });
});
