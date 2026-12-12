import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider, type AnyRouter } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { AdminDeviceView, ApiKeyView, DeviceView } from '../devices/api';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import { AdminDevicesPage, DevicesPage, LinkDevicePage } from './devices';

/** Visible text and drawn path of an icon button (D153): no text, the listed symbol. */
const look = (button: HTMLElement) => [button.textContent, button.querySelector('path')?.getAttribute('d')];

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const noContent = () => new Response(null, { status: 204 });
const problem = (status: number, code: string) =>
  new Response(JSON.stringify({ status, code, title: code }), { status, headers: { 'Content-Type': 'application/problem+json' } });

interface Call {
  readonly method: string;
  readonly path: string;
  readonly query: Record<string, string>;
  readonly body: unknown;
}

type Handler = (call: Call) => Response | undefined;

/** Fake API: records every call, answers through `handler`, everything else 501 (like the skeleton backend). */
function fakeApi(handler: Handler) {
  const calls: Call[] = [];
  const fetch = async (request: Request) => {
    const url = new URL(request.url);
    const text = request.method === 'GET' || request.method === 'DELETE' ? '' : await request.text();
    const call: Call = {
      method: request.method,
      path: url.pathname,
      query: Object.fromEntries(url.searchParams),
      body: text === '' ? undefined : (JSON.parse(text) as unknown),
    };
    calls.push(call);
    return handler(call) ?? problem(501, 'request.not_implemented');
  };
  return { calls, fetch };
}

const signedIn: AuthState = { status: 'signedIn', userId: 'u-1', role: 'admin', deviceId: 'd-current' };

function renderPage(page: ReactNode, fetch: (request: Request) => Promise<Response>, logout = vi.fn(() => Promise.resolve()), baseUrl = '') {
  const session = { subscribe: () => () => undefined, getState: () => signedIn, logout } as unknown as AuthSession;
  const services: AppServices = { baseUrl, session, api: createApiClient({ baseUrl: 'http://test', fetch }), events: {} as unknown as EventHub };
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const root = createRootRoute({ component: Outlet });
  const pageRoute = createRoute({ getParentRoute: () => root, path: '/', component: () => <>{page}</> });
  const loginRoute = createRoute({ getParentRoute: () => root, path: '/login', component: () => <p>login page</p> });
  const router: AnyRouter = createRouter({ routeTree: root.addChildren([pageRoute, loginRoute]), history: createMemoryHistory({ initialEntries: ['/'] }) });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={client}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return { router, logout };
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

const device = (id: string, name: string, extra: Partial<DeviceView> = {}): DeviceView => ({
  id, name, platform: 'web', appVersion: null, createdAt: '2026-11-01T10:00:00Z', lastSeenAt: '2026-12-01T10:00:00Z', revokedAt: null,
  current: false, apiKeyId: null, ...extra,
});

const apiKey = (id: string, name: string, valid = true): ApiKeyView => ({
  id, name, deviceId: `dev-${id}`, createdAt: '2026-11-01T10:00:00Z', lastUsedAt: '2026-12-01T10:00:00Z', valid,
});

const plaintextKey = `snk1_${'A'.repeat(43)}`;

describe('/devices: API keys', () => {
  it('shows a created key once with its copy fallback and never in the list', async () => {
    let keys: ApiKeyView[] = [];
    const api = fakeApi((call) => {
      if (call.path === '/api/v1/users/me/devices') return json([device('d-current', 'Snugshelf Web', { current: true })]);
      if (call.method === 'GET' && call.path === '/api/v1/users/me/api-keys') return json(keys);
      if (call.method === 'POST' && call.path === '/api/v1/users/me/api-keys') {
        keys = [apiKey('k-1', 'IPTV')];
        return json({ id: 'k-1', name: 'IPTV', deviceId: 'dev-k-1', createdAt: '2026-12-03T10:00:00Z', key: plaintextKey }, 201);
      }
      return undefined;
    });
    renderPage(<DevicesPage />, api.fetch);

    await screen.findByText('No API keys yet.');
    fireEvent.change(screen.getByLabelText('Key name'), { target: { value: '  IPTV ' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create API key' }));

    const shown = await screen.findByRole('region', { name: 'New API key' });
    expect(within(shown).getByLabelText<HTMLInputElement>('API key').value).toBe(plaintextKey);
    expect(api.calls.filter((c) => c.method === 'POST')).toEqual([{ method: 'POST', path: '/api/v1/users/me/api-keys', query: {}, body: { name: 'IPTV' } }]);
    // jsdom has no secure context: copying falls back to the selected field (D36).
    fireEvent.click(within(shown).getByRole('button', { name: 'Copy key' }));
    expect(await within(shown).findByText('Selected – press Ctrl+C (Mac: ⌘+C) to copy.')).toBeDefined();

    const row = (await screen.findByRole('cell', { name: 'IPTV' })).closest('tr') as HTMLElement;
    expect(within(row).getByText('Valid')).toBeDefined();
    expect(row.textContent).not.toContain(plaintextKey);

    fireEvent.click(within(shown).getByRole('button', { name: 'Done' }));
    expect(screen.queryByRole('region', { name: 'New API key' })).toBeNull();
    expect(screen.queryByDisplayValue(plaintextKey)).toBeNull();
    expect(document.body.textContent).not.toContain(plaintextKey);
  });

  it('shows the M3U and XMLTV URLs of the created key under the path prefix', async () => {
    const api = fakeApi((call) => {
      if (call.path === '/api/v1/users/me/devices') return json([]);
      if (call.method === 'GET' && call.path === '/api/v1/users/me/api-keys') return json([]);
      if (call.method === 'POST' && call.path === '/api/v1/users/me/api-keys') {
        return json({ id: 'k-1', name: 'Kodi', deviceId: 'dev-k-1', createdAt: '2026-12-03T10:00:00Z', key: plaintextKey }, 201);
      }
      return undefined;
    });
    renderPage(<DevicesPage />, api.fetch, undefined, '/snugshelf');

    await screen.findByText('No API keys yet.');
    fireEvent.change(screen.getByLabelText('Key name'), { target: { value: 'Kodi' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create API key' }));

    const shown = await screen.findByRole('region', { name: 'New API key' });
    // jsdom serves the test page at http://localhost:3000.
    expect(within(shown).getByLabelText<HTMLInputElement>('Channel list (M3U)').value).toBe(
      `http://localhost:3000/snugshelf/api/v1/iptv/channels.m3u?api_key=${plaintextKey}`,
    );
    expect(within(shown).getByLabelText<HTMLInputElement>('Guide (XMLTV)').value).toBe(`http://localhost:3000/snugshelf/api/v1/iptv/guide.xml?api_key=${plaintextKey}`);
    expect(within(shown).getByText('IPTV apps take these two URLs. Each app that plays at the same time needs its own key. The URLs contain the key, keep them just as secret.')).toBeDefined();
    fireEvent.click(within(shown).getByRole('button', { name: 'Copy channel list' }));
    expect(await within(shown).findByText('Selected – press Ctrl+C (Mac: ⌘+C) to copy.')).toBeDefined();
    expect(within(shown).getByRole('button', { name: 'Copy guide' })).toBeDefined();

    fireEvent.click(within(shown).getByRole('button', { name: 'Done' }));
    expect(document.body.textContent).not.toContain('api_key=');
    expect(screen.queryByDisplayValue(/api_key=/)).toBeNull();
  });

  it('maps the limit error code to its text', async () => {
    const api = fakeApi((call) => {
      if (call.path === '/api/v1/users/me/devices') return json([]);
      if (call.method === 'GET' && call.path === '/api/v1/users/me/api-keys') return json([]);
      if (call.method === 'POST' && call.path === '/api/v1/users/me/api-keys') return problem(409, 'apikey.limit_reached');
      return undefined;
    });
    renderPage(<DevicesPage />, api.fetch);

    fireEvent.change(await screen.findByLabelText('Key name'), { target: { value: 'One too many' } });
    fireEvent.click(screen.getByRole('button', { name: 'Create API key' }));

    expect((await screen.findByRole('alert')).textContent).toBe('There are already 25 API keys. Delete one before you create a new one.');
    expect(screen.queryByRole('region', { name: 'New API key' })).toBeNull();
  });

  it('deletes a key only after the confirmation and lists an invalid key as such', async () => {
    let keys = [apiKey('k-1', 'Script'), apiKey('k-2', 'Old box', false)];
    const api = fakeApi((call) => {
      if (call.path === '/api/v1/users/me/devices') return json([]);
      if (call.method === 'GET' && call.path === '/api/v1/users/me/api-keys') return json(keys);
      if (call.method === 'DELETE' && call.path === '/api/v1/users/me/api-keys/k-2') {
        keys = keys.filter((k) => k.id !== 'k-2');
        return noContent();
      }
      return undefined;
    });
    renderPage(<DevicesPage />, api.fetch);

    const row = (await screen.findByRole('cell', { name: 'Old box' })).closest('tr') as HTMLElement;
    expect(within(row).getByText('No longer valid')).toBeDefined();
    expect(look(within(row).getByRole('button', { name: 'Delete API key Old box' }))).toEqual(['', iconPaths.trash]);
    fireEvent.click(within(row).getByRole('button', { name: 'Delete API key Old box' }));
    expect(api.calls.some((c) => c.method === 'DELETE')).toBe(false);
    fireEvent.click(within(row).getByRole('button', { name: 'Delete “Old box” now' }));

    await waitFor(() => {
      expect(screen.queryByRole('cell', { name: 'Old box' })).toBeNull();
    });
    expect(api.calls.filter((c) => c.method === 'DELETE').map((c) => c.path)).toEqual(['/api/v1/users/me/api-keys/k-2']);
    expect(screen.getByRole('cell', { name: 'Script' })).toBeDefined();
  });
});

describe('/devices: own devices', () => {
  it('revoking the current device signs out like logout', async () => {
    const api = fakeApi((call) => {
      if (call.method === 'GET' && call.path === '/api/v1/users/me/devices') return json([device('d-current', 'Snugshelf Web', { current: true }), device('d-tv', 'Living room')]);
      if (call.path === '/api/v1/users/me/api-keys') return json([]);
      if (call.method === 'DELETE' && call.path === '/api/v1/users/me/devices/d-current') return noContent();
      return undefined;
    });
    const { router, logout } = renderPage(<DevicesPage />, api.fetch);

    const row = (await screen.findByRole('cell', { name: 'Snugshelf Web' })).closest('tr') as HTMLElement;
    expect(within(row).getByText('This device')).toBeDefined();
    fireEvent.click(within(row).getByRole('button', { name: 'Revoke Snugshelf Web' }));
    fireEvent.click(within(row).getByRole('button', { name: 'Revoke and sign out here' }));

    expect(await screen.findByText('login page')).toBeDefined();
    expect(router.state.location.pathname).toBe('/login');
    expect(logout).toHaveBeenCalledTimes(1);
    expect(api.calls.filter((c) => c.method === 'DELETE').map((c) => c.path)).toEqual(['/api/v1/users/me/devices/d-current']);
  });

  it('revoking another device keeps this sign-in and shows the device as revoked', async () => {
    let revokedAt: string | null = null;
    const api = fakeApi((call) => {
      if (call.method === 'GET' && call.path === '/api/v1/users/me/devices') {
        return json([device('d-current', 'Snugshelf Web', { current: true }), device('d-tv', 'Living room', { platform: 'android-tv', appVersion: '1.2', revokedAt })]);
      }
      if (call.path === '/api/v1/users/me/api-keys') return json([]);
      if (call.method === 'DELETE' && call.path === '/api/v1/users/me/devices/d-tv') {
        revokedAt = '2026-12-03T10:00:00Z';
        return noContent();
      }
      return undefined;
    });
    const { logout } = renderPage(<DevicesPage />, api.fetch);

    const row = (await screen.findByRole('cell', { name: 'Living room' })).closest('tr') as HTMLElement;
    expect(within(row).getByRole('cell', { name: 'android-tv 1.2' })).toBeDefined();
    fireEvent.click(within(row).getByRole('button', { name: 'Revoke Living room' }));
    fireEvent.click(within(row).getByRole('button', { name: 'Revoke “Living room” now' }));

    await waitFor(() => {
      expect(within(row).getByText(/^Revoked /)).toBeDefined();
    });
    expect(within(row).queryByRole('button', { name: 'Revoke Living room' })).toBeNull();
    expect(logout).not.toHaveBeenCalled();
  });

  it('maps device.not_found to its text', async () => {
    const api = fakeApi((call) => {
      if (call.method === 'GET' && call.path === '/api/v1/users/me/devices') return json([device('d-tv', 'Living room')]);
      if (call.path === '/api/v1/users/me/api-keys') return json([]);
      if (call.method === 'DELETE') return problem(404, 'device.not_found');
      return undefined;
    });
    renderPage(<DevicesPage />, api.fetch);

    const row = (await screen.findByRole('cell', { name: 'Living room' })).closest('tr') as HTMLElement;
    fireEvent.click(within(row).getByRole('button', { name: 'Revoke Living room' }));
    fireEvent.click(within(row).getByRole('button', { name: 'Revoke “Living room” now' }));

    expect((await screen.findByRole('alert')).textContent).toBe('This device does not exist (any more).');
  });
});

const lookup = { deviceName: 'Living room TV', platform: 'android-tv', appVersion: '2.0.1', ip: '192.0.2.15', createdAt: '2026-12-03T10:00:00Z', expiresAt: '2026-12-03T10:10:00Z' };

describe('/link', () => {
  it('looks up a code from the link right away and approves it with the code as typed', async () => {
    const api = fakeApi((call) => {
      if (call.path === '/api/v1/auth/device-code/lookup') return json(lookup);
      if (call.path === '/api/v1/auth/device-code/approve') return noContent();
      return undefined;
    });
    renderPage(<LinkDevicePage code="abcd-efgh" />, api.fetch);

    const shown = await screen.findByRole('region', { name: 'Device waiting for approval' });
    expect(screen.getByLabelText<HTMLInputElement>('Code').value).toBe('abcd-efgh');
    expect(within(shown).getByText('Living room TV')).toBeDefined();
    expect(within(shown).getByText('android-tv')).toBeDefined();
    expect(within(shown).getByText('2.0.1')).toBeDefined();
    expect(within(shown).getByText('192.0.2.15')).toBeDefined();
    expect(within(shown).getByRole('note').textContent).toBe(
      'Only approve a sign-in you started yourself on your own device. Whoever started it gets access to your account.',
    );

    fireEvent.click(within(shown).getByRole('button', { name: 'Approve sign-in' }));

    expect(await screen.findByText('The device is signed in now. You can go back to it.')).toBeDefined();
    expect(api.calls.map((c) => [c.path, c.body])).toEqual([
      ['/api/v1/auth/device-code/lookup', { userCode: 'abcd-efgh' }],
      ['/api/v1/auth/device-code/approve', { userCode: 'abcd-efgh' }],
    ]);
  });

  it('takes a typed code and denies it', async () => {
    const api = fakeApi((call) => {
      if (call.path === '/api/v1/auth/device-code/lookup') return json({ ...lookup, appVersion: null });
      if (call.path === '/api/v1/auth/device-code/deny') return noContent();
      return undefined;
    });
    renderPage(<LinkDevicePage />, api.fetch);

    const input = await screen.findByLabelText('Code');
    expect(api.calls).toEqual([]);
    fireEvent.change(input, { target: { value: ' WXYZ 2345 ' } });
    fireEvent.click(screen.getByRole('button', { name: 'Find device' }));
    const shown = await screen.findByRole('region', { name: 'Device waiting for approval' });
    const icon = (name: string) => within(shown).getByRole('button', { name }).querySelector('path')?.getAttribute('d');
    expect([icon('Approve sign-in'), icon('Deny')]).toEqual([iconPaths.check, iconPaths.ban]);
    fireEvent.click(within(shown).getByRole('button', { name: 'Deny' }));

    expect(await screen.findByText('The sign-in was denied. The device is not signed in.')).toBeDefined();
    expect(api.calls.map((c) => [c.path, c.body])).toEqual([
      ['/api/v1/auth/device-code/lookup', { userCode: 'WXYZ 2345' }],
      ['/api/v1/auth/device-code/deny', { userCode: 'WXYZ 2345' }],
    ]);
  });

  it('shows the text of a wrong code and no device', async () => {
    const api = fakeApi((call) => (call.path === '/api/v1/auth/device-code/lookup' ? problem(400, 'auth.code_invalid') : undefined));
    renderPage(<LinkDevicePage code="AAAA-BBBB" />, api.fetch);

    expect((await screen.findByRole('alert')).textContent).toBe('The code is unknown, expired or already used.');
    expect(screen.queryByRole('region', { name: 'Device waiting for approval' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Approve sign-in' })).toBeNull();
  });

  it('keeps the device shown when approving fails and names the error', async () => {
    const api = fakeApi((call) => {
      if (call.path === '/api/v1/auth/device-code/lookup') return json(lookup);
      if (call.path === '/api/v1/auth/device-code/approve') return problem(429, 'auth.too_many_attempts');
      return undefined;
    });
    renderPage(<LinkDevicePage code="AAAA-BBBB" />, api.fetch);

    fireEvent.click(await screen.findByRole('button', { name: 'Approve sign-in' }));

    expect((await screen.findByRole('alert')).textContent).toBe('Too many failed attempts. Please try again later.');
    expect(screen.queryByText('The device is signed in now. You can go back to it.')).toBeNull();
  });
});

const adminDevice = (id: string, name: string, userName: string, extra: Partial<AdminDeviceView> = {}): AdminDeviceView => ({
  id, userId: `id-${userName}`, userName, name, platform: 'web', appVersion: null, createdAt: '2026-11-01T10:00:00Z',
  lastSeenAt: '2026-12-01T10:00:00Z', revokedAt: null, apiKeyId: null, apiKeyDeleted: false, ...extra,
});

const userRow = (id: string, name: string) => ({
  id, name, role: 'user', isGuest: false, disabled: false, disabledAt: null, createdAt: '2026-11-01T10:00:00Z', lastLoginAt: null,
  lastActivityAt: null, maxAge: null, unratedPolicy: 'show', maxStreams: 0, maxTranscodes: 0, maxRemoteBitrate: 0, maxKeepMarks: 0,
  canCreateChannels: false,
});

describe('/admin/devices', () => {
  it('sends the user filter, the revoked toggle and the cursor', async () => {
    const api = fakeApi((call) => {
      if (call.path === '/api/v1/users') return json([userRow('id-alice', 'alice'), userRow('id-bob', 'bob')]);
      if (call.path !== '/api/v1/devices') return undefined;
      if (call.query.cursor === 'c-2') return json({ items: [adminDevice('d-3', 'Old phone', 'bob')], nextCursor: null });
      if (call.query.userId === 'id-bob') return json({ items: [adminDevice('d-2', 'Bob TV', 'bob')], nextCursor: 'c-2' });
      return json({ items: [adminDevice('d-1', 'Alice web', 'alice'), adminDevice('d-2', 'Bob TV', 'bob')], nextCursor: null });
    });
    renderPage(<AdminDevicesPage />, api.fetch);

    expect(await screen.findByRole('cell', { name: 'Alice web' })).toBeDefined();
    await screen.findByRole('option', { name: 'bob' });
    fireEvent.change(screen.getByLabelText('User'), { target: { value: 'id-bob' } });
    await waitFor(() => {
      expect(screen.queryByRole('cell', { name: 'Alice web' })).toBeNull();
    });
    fireEvent.click(screen.getByRole('checkbox', { name: 'Show revoked devices' }));
    expect(look(await screen.findByRole('button', { name: 'Load more' }))).toEqual(['', iconPaths.chevronDown]);
    fireEvent.click(screen.getByRole('button', { name: 'Load more' }));

    expect(await screen.findByRole('cell', { name: 'Old phone' })).toBeDefined();
    expect(screen.getByRole('cell', { name: 'Bob TV' })).toBeDefined();
    expect(screen.queryByRole('button', { name: 'Load more' })).toBeNull();
    expect(api.calls.filter((c) => c.path === '/api/v1/devices').map((c) => c.query)).toEqual([
      {},
      { userId: 'id-bob' },
      { userId: 'id-bob', includeRevoked: 'true' },
      { userId: 'id-bob', includeRevoked: 'true', cursor: 'c-2' },
    ]);
  });

  it('revokes a device of another user after the confirmation and marks a deleted key', async () => {
    let revokedAt: string | null = null;
    const api = fakeApi((call) => {
      if (call.path === '/api/v1/users') return json([]);
      if (call.method === 'GET' && call.path === '/api/v1/devices') {
        return json({
          items: [adminDevice('d-2', 'Bob TV', 'bob', { revokedAt }), adminDevice('d-9', 'IPTV', 'bob', { apiKeyId: 'k-9', apiKeyDeleted: true, revokedAt: '2026-12-01T10:00:00Z' })],
          nextCursor: null,
        });
      }
      if (call.method === 'DELETE' && call.path === '/api/v1/devices/d-2') {
        revokedAt = '2026-12-03T10:00:00Z';
        return noContent();
      }
      return undefined;
    });
    const { logout } = renderPage(<AdminDevicesPage />, api.fetch);

    const keyRow = (await screen.findByRole('cell', { name: 'IPTV' })).closest('tr') as HTMLElement;
    expect(within(keyRow).getByText('Key deleted')).toBeDefined();
    expect(within(keyRow).queryByRole('button')).toBeNull();
    const row = screen.getByRole('cell', { name: 'Bob TV' }).closest('tr') as HTMLElement;
    fireEvent.click(within(row).getByRole('button', { name: 'Revoke Bob TV of bob' }));
    fireEvent.click(within(row).getByRole('button', { name: 'Revoke “Bob TV” now' }));

    await waitFor(() => {
      expect(within(row).getByText(/^Revoked /)).toBeDefined();
    });
    expect(api.calls.filter((c) => c.method === 'DELETE').map((c) => c.path)).toEqual(['/api/v1/devices/d-2']);
    expect(logout).not.toHaveBeenCalled();
  });
});
