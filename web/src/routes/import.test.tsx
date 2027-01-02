import { QueryClient } from '@tanstack/react-query';
import { createMemoryHistory, createRouter, RouterProvider } from '@tanstack/react-router';
import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import type { AppServices } from '../app/context';
import { json, problem, route, selfImportTypes, setup } from '../import/testHarness';
import { initI18n } from '../i18n';
import { noSlots } from '../item/slots';
import { nav, routes } from './import';
import { rootRoute } from './root';

const typesPath = '/api/v1/self-import/types';
const unavailable = 'The import from Plex is not available right now. Try again later or ask an admin.';
const intro = /^Bring your own Plex data into your account/;
const addonOff = { addonId: 'snugshelf.plex', enabled: false };

/** Opens `/account/plex` directly in the real shell: settings sidebar with the link, next to it the page. */
function openPage(types: () => Response | Promise<Response>) {
  const router = createRouter({
    routeTree: rootRoute.addChildren([...routes]),
    history: createMemoryHistory({ initialEntries: ['/account/plex'] }),
    context: { nav, slots: noSlots, queryClient: new QueryClient(), services: {} as AppServices },
  });
  const test = setup((request) => {
    if (route(request, 'GET', typesPath)) return types();
    if (route(request, 'POST', '/api/v1/self-import/plex/pins')) return json({ pinId: '42', code: 'C', authUrl: 'https://app.plex.tv/auth', expiresAt: '2099-01-01T00:00:00Z' });
    if (route(request, 'GET', '/api/v1/self-import/plex/pins/42')) return json({ state: 'signedIn', session: 's-1', accountName: 'Owner' });
    if (route(request, 'GET', '/api/v1/self-import/plex/sessions/s-1/servers')) return json([]);
    return undefined;
  }, <RouterProvider router={router as never} />);
  const typeCalls = () => test.calls.filter((c) => c.path === typesPath).length;
  const plexCalls = () => test.calls.filter((c) => c.path.startsWith('/api/v1/self-import/plex')).map((c) => `${c.method} ${c.path}`);
  return { ...test, typeCalls, plexCalls };
}

const sidebar = () => screen.findByRole('navigation', { name: 'Settings' });
const link = () => screen.queryByRole('link', { name: 'Import from Plex' });
const signIn = () => screen.queryByRole('button', { name: 'Sign in to Plex' });

describe('self-import link and page by listSelfImportTypes', () => {
  beforeAll(async () => {
    await initI18n(['en']);
  });
  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
  });

  it('available: the link leads to the page, the page offers the sign-in', async () => {
    openPage(() => json(selfImportTypes));

    expect(await within(await sidebar()).findByRole('link', { name: 'Import from Plex' })).toHaveProperty('pathname', '/account/plex');
    expect(signIn()).not.toBeNull();
    expect(screen.getByText(intro)).toBeDefined();
    expect(screen.queryByText(unavailable)).toBeNull();
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it.each([
    ['no type', []],
    ['only a type of another addon', [{ type: 'org.example.other:other', addonId: 'org.example.other', labelKey: 'importSources.other' }]],
  ])('not available (%s): no link in the settings sidebar, the page explains it without a sign-in', async (_, types) => {
    const { plexCalls } = openPage(() => json(types));

    expect(await screen.findByText(unavailable)).toBeDefined();
    expect(await sidebar()).toBeDefined();
    expect(link()).toBeNull();
    expect(signIn()).toBeNull();
    expect(screen.queryByText(intro)).toBeNull();
    expect(plexCalls()).toEqual([]);
  });

  it('loading: neither link nor sign-in nor explanation, both after the answer', async () => {
    let answer: (response: Response) => void = () => undefined;
    const pending = new Promise<Response>((resolve) => { answer = resolve; });
    const { typeCalls } = openPage(() => pending);

    expect(await screen.findByText(intro)).toBeDefined();
    await waitFor(() => { expect(typeCalls()).toBe(1); });
    expect(await sidebar()).toBeDefined();
    expect(link()).toBeNull();
    expect(signIn()).toBeNull();
    expect(screen.queryByText(unavailable)).toBeNull();

    answer(json(selfImportTypes));
    expect(await screen.findByRole('button', { name: 'Sign in to Plex' })).toBeDefined();
    expect(link()).not.toBeNull();
  });

  it('error: the page shows it, no link, no sign-in and no explanation', async () => {
    const { plexCalls } = openPage(() => problem('server.unavailable', 503));

    expect((await screen.findByRole('alert')).textContent).toBe('The server is not available right now. Try again later.');
    expect(await sidebar()).toBeDefined();
    expect(link()).toBeNull();
    expect(signIn()).toBeNull();
    expect(screen.queryByText(unavailable)).toBeNull();
    expect(plexCalls()).toEqual([]);
  });

  it('switched off while the page is open: link and sign-in go, the page explains it', async () => {
    let types = selfImportTypes;
    const { send, typeCalls } = openPage(() => json(types));
    expect(await screen.findByRole('button', { name: 'Sign in to Plex' })).toBeDefined();
    const before = typeCalls();
    send('notice', {});
    expect(typeCalls()).toBe(before);

    types = [];
    send('addons-changed', addonOff);

    expect(await screen.findByText(unavailable)).toBeDefined();
    expect(link()).toBeNull();
    expect(signIn()).toBeNull();
    expect(await sidebar()).toBeDefined();
  });

  it('switched off after the sign-in: the choice of server and parts goes too', async () => {
    vi.spyOn(window, 'open').mockImplementation(() => null);
    let types = selfImportTypes;
    const { send, plexCalls } = openPage(() => json(types));
    fireEvent.click(await screen.findByRole('button', { name: 'Sign in to Plex' }));
    expect(await screen.findByText('Signed in to Plex as Owner.')).toBeDefined();

    types = [];
    send('addons-changed', addonOff);

    expect(await screen.findByText(unavailable)).toBeDefined();
    expect(screen.queryByText('Signed in to Plex as Owner.')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Start import' })).toBeNull();
    expect(plexCalls()).not.toContain('POST /api/v1/self-import/plex/jobs');
  });

  it('a failed reload keeps the running sign-in and shows the error above it', async () => {
    vi.spyOn(window, 'open').mockImplementation(() => null);
    let fail = false;
    const { send } = openPage(() => (fail ? problem('server.unavailable', 503) : json(selfImportTypes)));
    fireEvent.click(await screen.findByRole('button', { name: 'Sign in to Plex' }));
    expect(await screen.findByText('Signed in to Plex as Owner.')).toBeDefined();

    fail = true;
    send('addons-changed', { addonId: 'org.example.books', enabled: false });

    expect((await screen.findByRole('alert')).textContent).toBe('The server is not available right now. Try again later.');
    expect(screen.getByText('Signed in to Plex as Owner.')).toBeDefined();
    expect(link()).toBeNull();
  });
});
