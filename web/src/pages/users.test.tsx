import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient, type UserView } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import { AdminUsersPage, quotaPatch } from './users';

/** Visible text and drawn path of an icon button (D153): no text, the listed symbol. */
const look = (button: HTMLElement) => [button.textContent, button.querySelector('path')?.getAttribute('d')];

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const problem = (status: number, code: string) =>
  new Response(JSON.stringify({ status, code, title: code }), { status, headers: { 'Content-Type': 'application/problem+json' } });

function renderUsers(fetch: (request: Request) => Promise<Response>, cachedSettings?: unknown) {
  const state: AuthState = { status: 'signedIn', userId: 'admin-1', role: 'admin', deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  const services: AppServices = { baseUrl: '/base', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events: {} as unknown as EventHub };
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  if (cachedSettings !== undefined) client.setQueryData(['server-settings'], cachedSettings);
  const root = createRootRoute({ component: AdminUsersPage });
  const router = createRouter({ routeTree: root, history: createMemoryHistory({ initialEntries: ['/'] }) });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={client}>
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

const user = (id: string, name: string, role: string, canCreateChannels: boolean): UserView => ({
  id, name, role, isGuest: false, disabled: false, disabledAt: null, createdAt: '2026-11-01T10:00:00Z', lastLoginAt: null,
  lastActivityAt: null, maxAge: null, unratedPolicy: 'show', maxStreams: 0, maxTranscodes: 0, maxRemoteBitrate: 0, maxKeepMarks: 0,
  canCreateChannels, canRequest: true, canRequest4K: false, canRequestAdvanced: false, autoApprove: false, autoApprove4K: false,
});

interface Fake {
  readonly patches: { id: string; body: unknown }[];
  users: UserView[];
}

const settings = (liveTvCreators: string) => ({
  metadataLanguage: 'en-US', updatedAt: null, backdropEnabled: true, themeMusicEnabled: true, themeVolume: 50, themeDownload: false,
  featuredLibraryIds: [], liveTvCreators, liveTvDefaultPlayback: 'clientStitching',
});

function usersApi(fake: Fake, liveTvCreators: string, patchAnswer?: () => Response) {
  return async (request: Request) => {
    const path = new URL(request.url).pathname;
    if (request.method === 'GET' && path === '/api/v1/users') return json(fake.users);
    if (request.method === 'GET' && path === '/api/v1/libraries') return json([]);
    if (request.method === 'GET' && path === '/api/v1/server-settings') return json(settings(liveTvCreators));
    const patch = /^\/api\/v1\/users\/([^/]+)$/.exec(path);
    if (request.method === 'PATCH' && patch !== null) {
      const id = patch[1] ?? '';
      const body = JSON.parse(await request.text()) as Partial<UserView> & { clearMovieQuota?: boolean; clearShowQuota?: boolean };
      fake.patches.push({ id, body });
      if (patchAnswer !== undefined) return patchAnswer();
      const { clearMovieQuota, clearShowQuota, ...fields } = body;
      fake.users = fake.users.map((u) =>
        u.id === id
          ? { ...u, ...fields, ...(clearMovieQuota === true ? { movieQuota: null } : {}), ...(clearShowQuota === true ? { showQuota: null } : {}) }
          : u,
      );
      return json(fake.users.find((u) => u.id === id));
    }
    return json({}, 501);
  };
}

const rowOf = async (name: string) => (await screen.findByRole('cell', { name: new RegExp(`^${name}`) })).closest('tr') as HTMLElement;

describe('May create channels (M6)', () => {
  it('sends canCreateChannels true and false for a user and follows the refetched state', async () => {
    const fake: Fake = { patches: [], users: [user('admin-1', 'root', 'admin', false), user('u-1', 'alice', 'user', false)] };
    renderUsers(usersApi(fake, 'adminsAndAllowed'));

    const row = await rowOf('alice');
    expect(look(within(row).getByRole('button', { name: 'Delete' }))).toEqual(['', iconPaths.trash]);
    const toggle = within(row).getByRole<HTMLInputElement>('switch', { name: 'May create channels' });
    expect(toggle.checked).toBe(false);

    fireEvent.click(toggle);
    await waitFor(() => {
      expect(within(row).getByRole<HTMLInputElement>('switch', { name: 'May create channels' }).checked).toBe(true);
    });
    fireEvent.click(within(row).getByRole('switch', { name: 'May create channels' }));
    await waitFor(() => {
      expect(fake.patches).toEqual([
        { id: 'u-1', body: { canCreateChannels: true } },
        { id: 'u-1', body: { canCreateChannels: false } },
      ]);
    });
    await waitFor(() => {
      expect(within(row).getByRole<HTMLInputElement>('switch', { name: 'May create channels' }).checked).toBe(false);
    });
  });

  it('shows admins as always allowed without a switch', async () => {
    const fake: Fake = { patches: [], users: [user('admin-1', 'root', 'admin', false), user('u-1', 'alice', 'user', true)] };
    renderUsers(usersApi(fake, 'adminsAndAllowed'));

    const admin = await rowOf('root');
    expect(within(admin).queryByRole('switch')).toBeNull();
    expect(within(admin).getByText('Create channels: always (admin)')).toBeDefined();
    const alice = await rowOf('alice');
    expect(within(alice).getByRole<HTMLInputElement>('switch', { name: 'May create channels' }).checked).toBe(true);
    expect(within(alice).queryByText('Create channels: always (admin)')).toBeNull();
  });

  it('hints that the switch has no effect while only admins may create channels', async () => {
    const fake: Fake = { patches: [], users: [user('u-1', 'alice', 'user', true)] };
    renderUsers(usersApi(fake, 'admins'), settings('admins'));

    const row = await rowOf('alice');
    const hint = 'Takes effect only when the server settings let admins and allowed users create channels.';
    expect(within(row).getByText(hint)).toBeDefined();
    expect(within(row).getByRole('switch', { name: 'May create channels' }).getAttribute('aria-describedby')).toBe(within(row).getByText(hint).id);
  });

  it('shows no hint while admins and allowed users may create channels', async () => {
    const fake: Fake = { patches: [], users: [user('u-1', 'alice', 'user', true)] };
    renderUsers(usersApi(fake, 'adminsAndAllowed'), settings('adminsAndAllowed'));

    const row = await rowOf('alice');
    expect(screen.queryByText(/Takes effect only when/)).toBeNull();
    expect(within(row).getByRole('switch', { name: 'May create channels' }).getAttribute('aria-describedby')).toBeNull();
  });

  it('shows the error text of a refused change and keeps the stored state', async () => {
    const fake: Fake = { patches: [], users: [user('u-1', 'alice', 'user', false)] };
    renderUsers(usersApi(fake, 'adminsAndAllowed', () => problem(400, 'request.invalid')));

    const row = await rowOf('alice');
    fireEvent.click(within(row).getByRole('switch', { name: 'May create channels' }));

    expect(await screen.findByRole('alert')).toHaveProperty('textContent', 'The request is not valid.');
    expect(fake.patches).toEqual([{ id: 'u-1', body: { canCreateChannels: true } }]);
    expect(within(row).getByRole<HTMLInputElement>('switch', { name: 'May create channels' }).checked).toBe(false);
  });
});

describe('request quota body (D146)', () => {
  it('sets both values within the bounds, clears with both empty and refuses anything else', () => {
    expect(quotaPatch('movie', '5', '7')).toEqual({ movieQuota: { limit: 5, days: 7 } });
    expect(quotaPatch('show', ' 1000 ', '365')).toEqual({ showQuota: { limit: 1000, days: 365 } });
    expect(quotaPatch('show', '1', '1')).toEqual({ showQuota: { limit: 1, days: 1 } });
    expect(quotaPatch('movie', '', ' ')).toEqual({ clearMovieQuota: true });
    expect(quotaPatch('show', '', '')).toEqual({ clearShowQuota: true });
    expect([quotaPatch('movie', '0', '7'), quotaPatch('movie', '5', '400'), quotaPatch('movie', '5', ''), quotaPatch('movie', '1001', '7'), quotaPatch('movie', '2.5', '7')]).toEqual([
      null, null, null, null, null,
    ]);
  });
});

describe('request rights (D146)', () => {
  it('switches a right of a user and follows the refetched state', async () => {
    const fake: Fake = { patches: [], users: [user('u-1', 'alice', 'user', false)] };
    renderUsers(usersApi(fake, 'adminsAndAllowed'));

    const row = await rowOf('alice');
    const right = (name: string) => within(row).getByRole<HTMLInputElement>('switch', { name });
    expect([right('May request').checked, right('May request in 4K').checked, right('Approve requests automatically').checked]).toEqual([true, false, false]);
    fireEvent.click(right('May request in 4K'));
    fireEvent.click(right('Approve 4K requests automatically'));
    await waitFor(() => {
      expect(fake.patches).toEqual([
        { id: 'u-1', body: { canRequest4K: true } },
        { id: 'u-1', body: { autoApprove4K: true } },
      ]);
    });
    await waitFor(() => {
      expect(right('May request in 4K').checked).toBe(true);
    });
  });

  it('saves, clears and refuses a quota', async () => {
    const fake: Fake = { patches: [], users: [{ ...user('u-1', 'alice', 'user', false), showQuota: { limit: 3, days: 7 } }] };
    renderUsers(usersApi(fake, 'adminsAndAllowed'));

    const row = await rowOf('alice');
    expect(within(row).getByLabelText<HTMLInputElement>('Max. seasons for alice').value).toBe('3');
    expect(within(row).getByLabelText<HTMLInputElement>('Days of the season quota for alice').value).toBe('7');
    fireEvent.change(within(row).getByLabelText('Max. movies for alice'), { target: { value: '5' } });
    fireEvent.change(within(row).getByLabelText('Days of the movie quota for alice'), { target: { value: '30' } });
    fireEvent.click(within(row).getByRole('button', { name: 'Save movie quota for alice' }));
    fireEvent.change(within(row).getByLabelText('Max. seasons for alice'), { target: { value: '' } });
    fireEvent.change(within(row).getByLabelText('Days of the season quota for alice'), { target: { value: '' } });
    fireEvent.click(within(row).getByRole('button', { name: 'Save season quota for alice' }));
    await waitFor(() => {
      expect(fake.patches).toEqual([
        { id: 'u-1', body: { movieQuota: { limit: 5, days: 30 } } },
        { id: 'u-1', body: { clearShowQuota: true } },
      ]);
    });

    fireEvent.change(within(row).getByLabelText('Max. movies for alice'), { target: { value: '0' } });
    fireEvent.click(within(row).getByRole('button', { name: 'Save movie quota for alice' }));
    expect(within(row).getByRole('alert').textContent).toBe('A quota needs both values: 1 to 1000 movies or seasons within 1 to 365 days.');
    expect(fake.patches).toHaveLength(2);
  });

  it('shows admins and guests a line instead of the controls', async () => {
    const fake: Fake = {
      patches: [],
      users: [user('admin-1', 'root', 'admin', false), { ...user('g-1', 'guest', 'user', false), isGuest: true, canRequest: false }],
    };
    renderUsers(usersApi(fake, 'adminsAndAllowed'));

    const admin = await rowOf('root');
    expect(within(admin).getByText('Requests: every right, no quota (admin)')).toBeDefined();
    expect(within(admin).queryByRole('switch', { name: 'May request' })).toBeNull();
    const guest = await rowOf('guest');
    expect(within(guest).getByText('Guests cannot request')).toBeDefined();
    expect(within(guest).queryByRole('switch', { name: 'May request' })).toBeNull();
    expect(within(guest).queryByLabelText('Max. movies for guest')).toBeNull();
  });

  it('shows the server code of a refused right', async () => {
    const fake: Fake = { patches: [], users: [user('u-1', 'alice', 'user', false)] };
    renderUsers(usersApi(fake, 'adminsAndAllowed', () => problem(400, 'user.guest_no_requests')));

    const row = await rowOf('alice');
    fireEvent.click(within(row).getByRole('switch', { name: 'May choose request target, profile and root folder' }));
    expect(await screen.findByRole('alert')).toHaveProperty('textContent', 'Guests cannot get request rights.');
    expect(within(row).getByRole<HTMLInputElement>('switch', { name: 'May choose request target, profile and root folder' }).checked).toBe(false);
  });
});
