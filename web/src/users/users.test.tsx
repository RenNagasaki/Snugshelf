import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient, type UserView } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { AdminUsersPage } from '../pages/users';
import { limitsPatch } from './patches';
import { UserDetailPage } from './UserDetailPage';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const problem = (status: number, code: string) =>
  new Response(JSON.stringify({ status, code, title: code }), { status, headers: { 'Content-Type': 'application/problem+json' } });

const user = (id: string, name: string, role: string, canCreateChannels = false): UserView => ({
  id, name, role, isGuest: false, disabled: false, disabledAt: null, createdAt: '2026-11-01T10:00:00Z', lastLoginAt: null,
  lastActivityAt: null, maxAge: null, unratedPolicy: 'show', maxStreams: 0, maxTranscodes: 0, maxRemoteBitrate: 0, maxKeepMarks: 0,
  canCreateChannels, canRequest: true, canRequest4K: false, canRequestAdvanced: false, autoApprove: false, autoApprove4K: false,
});

const settings = (liveTvCreators: string) => ({
  metadataLanguage: 'en-US', updatedAt: null, backdropEnabled: true, themeMusicEnabled: true, themeVolume: 50, themeDownload: false,
  featuredLibraryIds: [], liveTvCreators, liveTvDefaultPlayback: 'clientStitching',
});

interface Sent {
  readonly method: string;
  readonly path: string;
  readonly query: string;
  readonly body: unknown;
}

interface Fake {
  users: UserView[];
  readonly sent: Sent[];
  liveTvCreators?: string;
  /** Answer for a writing request instead of the default; `undefined` = apply it to `users`. */
  answer?: (sent: Sent) => Response | undefined;
}

function fakeApi(fake: Fake) {
  return async (request: Request) => {
    const url = new URL(request.url);
    const path = url.pathname;
    if (request.method === 'GET' && path === '/api/v1/users') return json(fake.users);
    if (request.method === 'GET' && path === '/api/v1/libraries') return json([]);
    if (request.method === 'GET' && path === '/api/v1/server-settings') return json(settings(fake.liveTvCreators ?? 'adminsAndAllowed'));
    const text = await request.text();
    const sent: Sent = { method: request.method, path, query: url.search, body: text === '' ? undefined : JSON.parse(text) };
    fake.sent.push(sent);
    const custom = fake.answer?.(sent);
    if (custom !== undefined) return custom;
    const match = /^\/api\/v1\/users\/([^/]+)(?:\/([a-z-]+))?$/.exec(path);
    const id = match?.[1] ?? '';
    const action = match?.[2];
    if (request.method === 'PATCH') {
      const { clearMovieQuota, clearShowQuota, clearMaxAge, ...fields } = sent.body as Partial<UserView> & {
        clearMovieQuota?: boolean;
        clearShowQuota?: boolean;
        clearMaxAge?: boolean;
      };
      const cleared = {
        ...(clearMovieQuota === true ? { movieQuota: null } : {}),
        ...(clearShowQuota === true ? { showQuota: null } : {}),
        ...(clearMaxAge === true ? { maxAge: null } : {}),
      };
      fake.users = fake.users.map((u) => (u.id === id ? { ...u, ...fields, ...cleared } : u));
      return json(fake.users.find((u) => u.id === id));
    }
    if (request.method === 'DELETE') {
      fake.users = fake.users.filter((u) => u.id !== id);
      return new Response(null, { status: 204 });
    }
    if (request.method === 'POST' && (action === 'disable' || action === 'enable')) {
      fake.users = fake.users.map((u) => (u.id === id ? { ...u, disabled: action === 'disable' } : u));
      return json(fake.users.find((u) => u.id === id));
    }
    if (request.method === 'POST' && action === 'reset-code') return json({ code: 'ABCD-EFGH', expiresAt: '2026-12-12T10:00:00Z' });
    return json({}, 501);
  };
}

function renderAt(path: string, fake: Fake) {
  const state: AuthState = { status: 'signedIn', userId: 'admin-1', role: 'admin', deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  const services: AppServices = { baseUrl: '/base', session, api: createApiClient({ baseUrl: 'http://test', fetch: fakeApi(fake) }), events: {} as unknown as EventHub };
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const root = createRootRoute({ component: Outlet });
  const list = createRoute({ getParentRoute: () => root, path: '/admin/users', component: AdminUsersPage });
  const detail = createRoute({
    getParentRoute: () => root,
    path: '/admin/users/$id',
    component: function Detail() {
      const { id } = detail.useParams();
      return <UserDetailPage key={id} id={id} />;
    },
  });
  const router = createRouter({ routeTree: root.addChildren([list, detail]), history: createMemoryHistory({ initialEntries: [path] }) });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={client}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return router;
}

const section = (name: string) => screen.getByRole('group', { name });
const heading = (name: string) => screen.findByRole('heading', { level: 2, name });

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('users list', () => {
  it('shows name links to the detail page and no controls in the rows', async () => {
    const fake: Fake = { sent: [], users: [user('admin-1', 'root', 'admin'), { ...user('u-1', 'alice', 'user'), isGuest: true, disabled: true }] };
    renderAt('/admin/users', fake);

    const link = await screen.findByRole('link', { name: 'alice' });
    expect(link.getAttribute('href')).toBe('/admin/users/u-1');
    expect(screen.getByRole('link', { name: 'root' }).getAttribute('href')).toBe('/admin/users/admin-1');
    const rows = screen.getAllByRole('row').slice(1);
    const visibleText = (cell: HTMLElement) =>
      [...cell.childNodes].filter((node) => !(node instanceof HTMLElement && node.getAttribute('aria-hidden') === 'true')).map((node) => node.textContent).join('');
    expect(rows.map((row) => visibleText(within(row).getByRole('rowheader')))).toEqual(['root (you)', 'alice']);
    expect(rows.map((row) => within(row).getAllByRole('cell').slice(0, 2).map((c) => c.textContent))).toEqual([
      ['Admin', 'active'],
      ['User, Guest', 'disabled'],
    ]);
    for (const row of rows) expect(row.querySelectorAll('button, input, select')).toHaveLength(0);
  });

  it('shows each picture from its avatarUrl below the base URL and the initials without one', async () => {
    const fake: Fake = { sent: [], users: [{ ...user('admin-1', 'root', 'admin'), avatarUrl: 'api/v1/users/admin-1/avatar?v=0a1b2c3d&st=s' }, user('u-1', 'Alice Brown', 'user')] };
    renderAt('/admin/users', fake);

    await screen.findByRole('link', { name: 'Alice Brown' });
    const [root, alice] = screen.getAllByRole('rowheader');
    expect(root?.querySelector('img')?.getAttribute('src')).toBe('/base/api/v1/users/admin-1/avatar?v=0a1b2c3d&st=s');
    expect(alice?.querySelector('img')).toBeNull();
    expect(alice?.querySelector('[data-avatar="initials"]')?.textContent).toBe('AB');
  });

  it('falls back to the initials when the picture fails to load', async () => {
    const fake: Fake = { sent: [], users: [{ ...user('admin-1', 'root', 'admin'), avatarUrl: 'api/v1/users/admin-1/avatar?v=0a1b2c3d&st=s' }] };
    renderAt('/admin/users', fake);

    await screen.findByRole('link', { name: 'root' });
    const header = screen.getByRole('rowheader');
    fireEvent.error(header.querySelector('img') as HTMLImageElement);
    expect(header.querySelector('img')).toBeNull();
    expect(header.querySelector('[data-avatar="initials"]')?.textContent).toBe('RO');
  });

  it('opens the detail page from the name', async () => {
    const fake: Fake = { sent: [], users: [user('u-1', 'alice', 'user')] };
    const router = renderAt('/admin/users', fake);
    fireEvent.click(await screen.findByRole('link', { name: 'alice' }));
    expect(await heading('alice')).toBeDefined();
    expect(router.state.location.pathname).toBe('/admin/users/u-1');
  });
});

describe('user detail page', () => {
  it('shows the labelled sections of a user, each form with exactly one Save', async () => {
    const fake: Fake = { sent: [], users: [user('admin-1', 'root', 'admin'), user('u-1', 'alice', 'user')] };
    renderAt('/admin/users/u-1', fake);

    expect(await heading('alice')).toBeDefined();
    const groups = screen.getAllByRole('group').map((g) => g.querySelector('legend')?.textContent);
    expect(groups).toEqual(['Age rating', 'Playback limits', 'Keep mark quota', 'Requests', 'Movie quota', 'Season quota', 'Live TV']);
    for (const name of ['Playback limits', 'Keep mark quota', 'Requests']) {
      expect(within(section(name)).getAllByRole('button', { name: 'Save' })).toHaveLength(1);
    }
    expect(screen.getByLabelText('Highest age rating')).toBeDefined();
    expect(screen.getByLabelText('Titles without an age rating')).toBeDefined();
    expect(screen.getByLabelText('Max. streams')).toBeDefined();
    expect(screen.getByLabelText('Max. transcodes')).toBeDefined();
    expect(screen.getByLabelText('Max. remote bitrate in Mbit/s')).toBeDefined();
    expect(screen.getByLabelText('Max. keep marks').getAttribute('aria-describedby')).toBe(screen.getByText('0 = unlimited, keeping cannot be forbidden.').id);
    for (const name of ['Reset code', 'Disable', 'Make admin', 'Delete']) expect(screen.getByRole('button', { name })).toBeDefined();
    expect(screen.getByRole('heading', { name: 'Delete user' })).toBeDefined();
    expect(screen.getByRole('link', { name: 'All users' }).getAttribute('href')).toBe('/admin/users');
  });

  it('hides the sections that do not apply to admins', async () => {
    const fake: Fake = { sent: [], users: [user('admin-1', 'root', 'admin'), user('admin-2', 'boss', 'admin')] };
    renderAt('/admin/users/admin-2', fake);

    expect(await heading('boss')).toBeDefined();
    expect(screen.getAllByRole('group').map((g) => g.querySelector('legend')?.textContent)).toEqual(['Playback limits', 'Keep mark quota']);
    expect(screen.getByText('Admins see every title, have every request right and may always create channels.')).toBeDefined();
    expect(screen.queryByRole('switch')).toBeNull();
    expect(screen.getByRole('button', { name: 'Make user' })).toBeDefined();
  });

  it('shows the own account without disable, role change and delete', async () => {
    const fake: Fake = { sent: [], users: [user('admin-1', 'root', 'admin')] };
    renderAt('/admin/users/admin-1', fake);

    expect(await heading('root (you)')).toBeDefined();
    expect(screen.getAllByRole('button').map((b) => b.getAttribute('aria-label') ?? b.textContent)).toEqual(['Reset code', 'Save', 'Save']);
    expect(screen.queryByRole('heading', { name: 'Delete user' })).toBeNull();
  });

  it('shows a notice with the way back for an unknown id', async () => {
    const fake: Fake = { sent: [], users: [user('admin-1', 'root', 'admin')] };
    renderAt('/admin/users/nobody', fake);

    expect((await screen.findByRole('status')).textContent).toBe('This user does not exist.');
    expect(screen.getByRole('link', { name: 'All users' }).getAttribute('href')).toBe('/admin/users');
    expect(screen.queryByRole('group')).toBeNull();
  });

  it('saves the limits with the body of limitsPatch and refuses a negative value without a request', async () => {
    const fake: Fake = { sent: [], users: [user('u-1', 'alice', 'user')] };
    renderAt('/admin/users/u-1', fake);
    await heading('alice');

    fireEvent.change(screen.getByLabelText('Max. streams'), { target: { value: '2' } });
    fireEvent.change(screen.getByLabelText('Max. transcodes'), { target: { value: '1' } });
    fireEvent.change(screen.getByLabelText('Max. remote bitrate in Mbit/s'), { target: { value: '8.5' } });
    fireEvent.click(within(section('Playback limits')).getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      expect(fake.sent).toEqual([{ method: 'PATCH', path: '/api/v1/users/u-1', query: '', body: limitsPatch('2', '1', '8.5') }]);
    });
    expect(fake.sent[0]?.body).toEqual({ maxStreams: 2, maxTranscodes: 1, maxRemoteBitrate: 8_500_000 });
    await waitFor(() => {
      expect(screen.getByLabelText<HTMLInputElement>('Max. remote bitrate in Mbit/s').value).toBe('8.5');
    });

    fireEvent.change(screen.getByLabelText('Max. streams'), { target: { value: '-1' } });
    fireEvent.click(within(section('Playback limits')).getByRole('button', { name: 'Save' }));
    expect(within(section('Playback limits')).getByRole('alert').textContent).toBe('Limits must be empty (unlimited) or 0 and higher.');
    expect(fake.sent).toHaveLength(1);
  });

  it('saves the keep quota', async () => {
    const fake: Fake = { sent: [], users: [{ ...user('u-1', 'alice', 'user'), maxKeepMarks: 5 }] };
    renderAt('/admin/users/u-1', fake);
    await heading('alice');

    expect(screen.getByLabelText<HTMLInputElement>('Max. keep marks').value).toBe('5');
    fireEvent.change(screen.getByLabelText('Max. keep marks'), { target: { value: '' } });
    fireEvent.click(within(section('Keep mark quota')).getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      expect(fake.sent.map((s) => s.body)).toEqual([{ maxKeepMarks: 0 }]);
    });
  });

  it('saves the age rating at once', async () => {
    const fake: Fake = { sent: [], users: [{ ...user('u-1', 'alice', 'user'), maxAge: 12 }] };
    renderAt('/admin/users/u-1', fake);
    await heading('alice');

    expect(screen.getByLabelText<HTMLSelectElement>('Highest age rating').value).toBe('12');
    fireEvent.change(screen.getByLabelText('Highest age rating'), { target: { value: '' } });
    fireEvent.change(screen.getByLabelText('Titles without an age rating'), { target: { value: 'hide' } });
    await waitFor(() => {
      expect(fake.sent.map((s) => s.body)).toEqual([{ clearMaxAge: true }, { unratedPolicy: 'hide' }]);
    });
    await waitFor(() => {
      expect(screen.getByLabelText<HTMLSelectElement>('Titles without an age rating').value).toBe('hide');
    });
    expect(screen.getByLabelText<HTMLSelectElement>('Highest age rating').value).toBe('');
  });

  it('sends only the movie quota when only it changed, and refuses an invalid quota without a request', async () => {
    const fake: Fake = { sent: [], users: [{ ...user('u-1', 'alice', 'user'), showQuota: { limit: 3, days: 7 } }] };
    renderAt('/admin/users/u-1', fake);
    await heading('alice');

    expect(screen.getByLabelText<HTMLInputElement>('Max. seasons').value).toBe('3');
    expect(screen.getByLabelText<HTMLInputElement>('Days of the season quota').value).toBe('7');
    fireEvent.change(screen.getByLabelText('Max. movies'), { target: { value: '5' } });
    fireEvent.change(screen.getByLabelText('Days of the movie quota'), { target: { value: '30' } });
    fireEvent.click(within(section('Requests')).getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      expect(fake.sent.map((s) => s.body)).toEqual([{ movieQuota: { limit: 5, days: 30 } }]);
    });
    await waitFor(() => {
      expect(screen.getByLabelText<HTMLInputElement>('Max. movies').value).toBe('5');
    });

    fireEvent.change(screen.getByLabelText('Max. seasons'), { target: { value: '0' } });
    fireEvent.click(within(section('Requests')).getByRole('button', { name: 'Save' }));
    expect(within(section('Requests')).getByRole('alert').textContent).toBe('A quota needs both values: 1 to 1000 movies or seasons within 1 to 365 days.');
    expect(fake.sent).toHaveLength(1);
  });

  it('switches request rights one PATCH each and shows guests a line instead', async () => {
    const fake: Fake = { sent: [], users: [user('u-1', 'alice', 'user'), { ...user('g-1', 'guest', 'user'), isGuest: true, canRequest: false }] };
    renderAt('/admin/users/u-1', fake);
    await heading('alice');

    const right = (name: string) => screen.getByRole<HTMLInputElement>('switch', { name });
    expect([right('May request').checked, right('May request in 4K').checked, right('Approve requests automatically').checked]).toEqual([true, false, false]);
    fireEvent.click(right('May request in 4K'));
    await waitFor(() => {
      expect(right('May request in 4K').checked).toBe(true);
    });
    fireEvent.click(right('Approve 4K requests automatically'));
    await waitFor(() => {
      expect(fake.sent.map((s) => s.body)).toEqual([{ canRequest4K: true }, { autoApprove4K: true }]);
    });

    cleanup();
    renderAt('/admin/users/g-1', fake);
    await heading('guest');
    expect(within(section('Requests')).getByText('Guests cannot request')).toBeDefined();
    expect(screen.queryByRole('switch', { name: 'May request' })).toBeNull();
    expect(screen.queryByLabelText('Max. movies')).toBeNull();
  });

  it('shows the server code of a refused right next to the switches', async () => {
    const fake: Fake = { sent: [], users: [user('u-1', 'alice', 'user')], answer: () => problem(400, 'user.guest_no_requests') };
    renderAt('/admin/users/u-1', fake);
    await heading('alice');

    fireEvent.click(screen.getByRole('switch', { name: 'May choose request target, profile and root folder' }));
    expect((await within(section('Requests')).findByRole('alert')).textContent).toBe('Guests cannot get request rights.');
    expect(screen.getByRole<HTMLInputElement>('switch', { name: 'May choose request target, profile and root folder' }).checked).toBe(false);
  });

  it('switches May create channels and hints while only admins may create channels', async () => {
    const fake: Fake = { sent: [], users: [user('u-1', 'alice', 'user')], liveTvCreators: 'admins' };
    renderAt('/admin/users/u-1', fake);
    await heading('alice');

    const hint = 'Takes effect only when the server settings let admins and allowed users create channels.';
    const toggle = () => within(section('Live TV')).getByRole<HTMLInputElement>('switch', { name: 'May create channels' });
    expect((await within(section('Live TV')).findByText(hint)).id).toBe(toggle().getAttribute('aria-describedby'));
    fireEvent.click(toggle());
    await waitFor(() => {
      expect(toggle().checked).toBe(true);
    });
    expect(fake.sent.map((s) => s.body)).toEqual([{ canCreateChannels: true }]);
  });

  it('shows no channel hint while admins and allowed users may create channels', async () => {
    const fake: Fake = { sent: [], users: [user('u-1', 'alice', 'user', true)] };
    renderAt('/admin/users/u-1', fake);
    await heading('alice');

    await waitFor(() => {
      expect(within(section('Live TV')).getByRole<HTMLInputElement>('switch', { name: 'May create channels' }).checked).toBe(true);
    });
    expect(screen.queryByText(/Takes effect only when/)).toBeNull();
  });

  it('shows a 409 on Make user next to the account actions and keeps the role', async () => {
    const fake: Fake = {
      sent: [],
      users: [user('admin-1', 'root', 'admin'), user('admin-2', 'boss', 'admin')],
      answer: (sent) => (sent.method === 'PATCH' ? problem(409, 'user.last_admin') : undefined),
    };
    renderAt('/admin/users/admin-2', fake);
    await heading('boss');

    fireEvent.click(screen.getByRole('button', { name: 'Make user' }));
    const account = screen.getByRole('region', { name: 'Account' });
    expect((await within(account).findByRole('alert')).textContent).toBe('The last active admin cannot be disabled, deleted or demoted.');
    expect(fake.sent).toEqual([{ method: 'PATCH', path: '/api/v1/users/admin-2', query: '', body: { role: 'user' } }]);
    expect(within(account).getByRole('button', { name: 'Make user' })).toBeDefined();
  });

  it('disables and enables, and shows a reset code once', async () => {
    const fake: Fake = { sent: [], users: [user('u-1', 'alice', 'user')] };
    renderAt('/admin/users/u-1', fake);
    await heading('alice');

    fireEvent.click(screen.getByRole('button', { name: 'Disable' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Enable' }));
    await screen.findByRole('button', { name: 'Disable' });
    fireEvent.click(screen.getByRole('button', { name: 'Reset code' }));
    const result = await screen.findByRole('region', { name: 'New reset code' });
    expect(within(result).getByLabelText<HTMLInputElement>('Code').value).toBe('ABCD-EFGH');
    expect(fake.sent.map((s) => `${s.method} ${s.path}`)).toEqual([
      'POST /api/v1/users/u-1/disable',
      'POST /api/v1/users/u-1/enable',
      'POST /api/v1/users/u-1/reset-code',
    ]);
  });

  it('deletes with purge history and returns to the list', async () => {
    const fake: Fake = { sent: [], users: [user('admin-1', 'root', 'admin'), user('u-1', 'alice', 'user')] };
    const router = renderAt('/admin/users/u-1', fake);
    await heading('alice');

    fireEvent.click(screen.getByRole('button', { name: 'Delete' }));
    fireEvent.click(screen.getByRole('checkbox', { name: 'Delete watch history instead of anonymizing it' }));
    fireEvent.click(screen.getByRole('button', { name: 'Delete alice for good' }));
    expect(await heading('Users')).toBeDefined();
    expect(router.state.location.pathname).toBe('/admin/users');
    expect(fake.sent).toEqual([{ method: 'DELETE', path: '/api/v1/users/u-1', query: '?purgeHistory=true', body: undefined }]);
    await waitFor(() => {
      expect(screen.queryByRole('link', { name: 'alice' })).toBeNull();
    });
    expect(screen.getByRole('link', { name: 'root' })).toBeDefined();
  });

  it('cancels the delete without a request', async () => {
    const fake: Fake = { sent: [], users: [user('u-1', 'alice', 'user')] };
    renderAt('/admin/users/u-1', fake);
    await heading('alice');

    fireEvent.click(screen.getByRole('button', { name: 'Delete' }));
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('button', { name: 'Delete alice for good' })).toBeNull();
    expect(fake.sent).toEqual([]);
  });
});
