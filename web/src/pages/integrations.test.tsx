import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider, type AnyRouter, type RouteComponent } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import type { ArrInstanceView, ArrTestResult } from '../integrations/arrInstances';
import type { ArrRequestTargetView } from '../integrations/targets';
import * as integrations from '../routes/integrations';
import { AdminIntegrationsPage } from './integrations';

/** Visible text and drawn path of an icon button (D153): no text, the listed symbol. */
const look = (button: HTMLElement) => [button.textContent, button.querySelector('path')?.getAttribute('d')];

interface Call {
  readonly method: string;
  readonly path: string;
  readonly body: unknown;
}

type Handler = (call: Call) => Response | Promise<Response> | undefined;

const json = (body: unknown, status = 200) =>
  new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const problem = (code: string, status: number) =>
  new Response(JSON.stringify({ status, code, title: code, detail: 'server text' }), { status, headers: { 'Content-Type': 'application/problem+json' } });

const admin: AuthState = { status: 'signedIn', userId: 'admin-1', role: 'admin', deviceId: 'd1' };
const user: AuthState = { status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd2' };

function instance(over: Partial<ArrInstanceView> = {}): ArrInstanceView {
  return {
    id: 'arr-1',
    kind: 'sonarr',
    name: 'Sonarr',
    baseUrl: 'http://sonarr:8989',
    pathMappings: [],
    removeEntryAfterDelete: false,
    hasWebhookSecret: true,
    createdAt: '2026-12-01T00:00:00Z',
    targets: [],
    ...over,
  };
}

/** Fake API: the instance list by default, everything else from `handler`, recorded in `calls`. */
function fakeApi(list: readonly ArrInstanceView[], handler: Handler = () => undefined) {
  const calls: Call[] = [];
  const fetch = async (request: Request) => {
    const path = new URL(request.url).pathname;
    const text = request.method === 'GET' ? '' : await request.text();
    const call: Call = { method: request.method, path, body: text === '' ? undefined : JSON.parse(text) };
    calls.push(call);
    const answer = await handler(call);
    if (answer !== undefined) return answer;
    if (call.method === 'GET' && path === '/api/v1/integrations/arr') return json(list);
    if (call.method === 'GET' && path === '/api/v1/youtube/settings')
      return json({ clientId: null, hasSecret: false, redirectUri: 'http://test/api/v1/youtube/oauth/callback' });
    return problem('request.not_implemented', 501);
  };
  return { calls, fetch };
}

function servicesFor(fetch: (request: Request) => Promise<Response>, auth: AuthState = admin): AppServices {
  const session = { subscribe: () => () => undefined, getState: () => auth } as unknown as AuthSession;
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  return { baseUrl: '/snug', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
}

const newClient = () => new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000 } } });

function renderComponent(Component: RouteComponent, services: AppServices, client: QueryClient) {
  const root = createRootRoute({ component: Outlet, notFoundComponent: () => null });
  const page = createRoute({ getParentRoute: () => root, path: '/', component: Component });
  const router: AnyRouter = createRouter({ routeTree: root.addChildren([page]), history: createMemoryHistory({ initialEntries: ['/'] }) });
  return render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={client}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
}

function renderPage(list: readonly ArrInstanceView[], handler?: Handler, client = newClient()) {
  const api = fakeApi(list, handler);
  renderComponent(AdminIntegrationsPage, servicesFor(api.fetch), client);
  return { ...api, client };
}

const writes = (calls: readonly Call[]) => calls.filter((c) => c.method !== 'GET');

const type = (label: string | RegExp, value: string, scope: HTMLElement = document.body) => {
  fireEvent.change(within(scope).getByLabelText(label), { target: { value } });
};

const created = (over: Partial<ArrInstanceView> = {}) => ({ instance: instance({ id: 'arr-new', ...over }), webhookSecret: 'whs_secret_123' });

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('create an instance', () => {
  it('sends kind, name, URL, key, the filled mappings and the switch, then shows secret and absolute webhook URL once', async () => {
    const { calls } = renderPage([], (call) => (call.method === 'POST' ? json(created({ kind: 'radarr', name: 'Radarr' }), 201) : undefined));
    expect(await screen.findByText('No Sonarr or Radarr instance yet.')).toBeDefined();
    fireEvent.click(screen.getByRole('button', { name: 'Add instance' }));
    const form = screen.getByRole('form', { name: 'New instance' });
    fireEvent.change(within(form).getByLabelText('Kind'), { target: { value: 'radarr' } });
    type('Name', ' Radarr ', form);
    type('URL', 'http://radarr:7878', form);
    type('API key', 'key-abc', form);
    fireEvent.click(within(form).getByRole('button', { name: 'Add path mapping' }));
    fireEvent.click(within(form).getByRole('button', { name: 'Add path mapping' }));
    fireEvent.click(within(form).getByRole('button', { name: 'Add path mapping' }));
    type('*arr path 1', '/movies', form);
    type('Snugshelf path 1', '/media/movies', form);
    type('*arr path 3', 'C:\\Films\\', form);
    type('Snugshelf path 3', '/media/films', form);
    fireEvent.click(within(form).getByLabelText('Remove the entry after deleting'));
    fireEvent.click(within(form).getByRole('button', { name: 'Save' }));

    const panel = await screen.findByRole('region', { name: 'Webhook for Radarr' });
    expect(writes(calls)).toEqual([
      {
        method: 'POST',
        path: '/api/v1/integrations/arr',
        body: {
          kind: 'radarr',
          name: 'Radarr',
          baseUrl: 'http://radarr:7878',
          apiKey: 'key-abc',
          pathMappings: [
            { from: '/movies', to: '/media/movies' },
            { from: 'C:\\Films\\', to: '/media/films' },
          ],
          removeEntryAfterDelete: true,
        },
      },
    ]);
    expect(within(panel).getByLabelText<HTMLInputElement>('Webhook secret').value).toBe('whs_secret_123');
    expect(within(panel).getByLabelText<HTMLInputElement>('Webhook URL').value).toBe(`${window.location.origin}/snug/api/v1/hooks/arr/arr-new`);
    expect(screen.queryByRole('form', { name: 'New instance' })).toBeNull();
  });

  it('drops the secret when the page is left and opened again, though the list stays cached', async () => {
    const first = renderPage([], (call) => (call.method === 'POST' ? json(created(), 201) : undefined));
    fireEvent.click(await screen.findByRole('button', { name: 'Add instance' }));
    type('Name', 'Sonarr');
    type('URL', 'http://sonarr:8989');
    type('API key', 'k');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    expect(await screen.findByDisplayValue('whs_secret_123')).toBeDefined();
    cleanup();

    renderPage([instance({ id: 'arr-new' })], undefined, first.client);
    expect(await screen.findByRole('article', { name: 'Sonarr' })).toBeDefined();
    expect(screen.queryByDisplayValue('whs_secret_123')).toBeNull();
    expect(screen.queryByRole('region', { name: 'Webhook for Sonarr' })).toBeNull();
  });

  it('marks a duplicate *arr path at its row and sends nothing', async () => {
    const { calls } = renderPage([]);
    fireEvent.click(await screen.findByRole('button', { name: 'Add instance' }));
    type('Name', 'Sonarr');
    type('URL', 'http://sonarr:8989');
    type('API key', 'k');
    fireEvent.click(screen.getByRole('button', { name: 'Add path mapping' }));
    fireEvent.click(screen.getByRole('button', { name: 'Add path mapping' }));
    type('*arr path 1', '/tv');
    type('Snugshelf path 1', '/media/tv');
    type('*arr path 2', ' /tv/ ');
    type('Snugshelf path 2', '/media/other');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));

    expect(screen.getByLabelText('*arr path 2').getAttribute('aria-invalid')).toBe('true');
    expect(screen.getByLabelText('*arr path 1').getAttribute('aria-invalid')).toBe('false');
    expect(screen.getAllByText('This *arr path is already mapped above.')).toHaveLength(1);
    expect(writes(calls)).toEqual([]);
  });

  it('hides "Add path mapping" at 50 rows', async () => {
    renderPage([]);
    fireEvent.click(await screen.findByRole('button', { name: 'Add instance' }));
    for (let i = 0; i < 49; i += 1) fireEvent.click(screen.getByRole('button', { name: 'Add path mapping' }));
    expect(screen.getByRole('button', { name: 'Add path mapping' })).toBeDefined();
    fireEvent.click(screen.getByRole('button', { name: 'Add path mapping' }));
    expect(screen.getByLabelText('*arr path 50')).toBeDefined();
    expect(screen.queryByRole('button', { name: 'Add path mapping' })).toBeNull();
    expect(screen.getByText('At most 50 path mappings.')).toBeDefined();
  });

  it.each([
    ['arr.url_invalid', 'The URL is not valid.'],
    ['arr.path_mapping_invalid', 'A path mapping is not valid.'],
    ['arr.api_key_required', 'An API key is required.'],
  ])('shows the text of %s at the form, not the server message', async (code, text) => {
    renderPage([], (call) => (call.method === 'POST' ? problem(code, 400) : undefined));
    fireEvent.click(await screen.findByRole('button', { name: 'Add instance' }));
    type('Name', 'Sonarr');
    type('URL', 'http://sonarr:8989');
    type('API key', 'k');
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    const form = screen.getByRole('form', { name: 'New instance' });
    expect((await within(form).findByRole('alert')).textContent).toBe(text);
    expect(screen.queryByText('server text')).toBeNull();
  });
});

describe('edit an instance', () => {
  const stored = instance({
    pathMappings: [
      { from: '/tv', to: '/media/tv' },
      { from: '/anime', to: '/media/anime' },
    ],
    removeEntryAfterDelete: true,
  });

  it('sends kind null, apiKey null for an empty key field and the complete remaining mapping list', async () => {
    const { calls } = renderPage([stored], (call) => (call.method === 'PUT' ? json({ ...stored, name: 'Sonarr 4K' }) : undefined));
    expect(look(await screen.findByRole('button', { name: 'Edit: Sonarr' }))).toEqual(['', iconPaths.edit]);
    fireEvent.click(screen.getByRole('button', { name: 'Edit: Sonarr' }));
    const form = screen.getByRole('form', { name: 'Edit Sonarr' });
    expect(within(form).getByLabelText<HTMLSelectElement>('Kind').disabled).toBe(true);
    expect(within(form).getByText('Leave empty to keep the stored API key.')).toBeDefined();
    type('Name', 'Sonarr 4K', form);
    expect(look(within(form).getByRole('button', { name: 'Remove path mapping 1' }))).toEqual(['', iconPaths.cross]);
    fireEvent.click(within(form).getByRole('button', { name: 'Remove path mapping 1' }));
    fireEvent.click(within(form).getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('\u201cSonarr 4K\u201d saved.')).toBeDefined();
    expect(writes(calls)).toEqual([
      {
        method: 'PUT',
        path: '/api/v1/integrations/arr/arr-1',
        body: {
          kind: null,
          name: 'Sonarr 4K',
          baseUrl: 'http://sonarr:8989',
          apiKey: null,
          pathMappings: [{ from: '/anime', to: '/media/anime' }],
          removeEntryAfterDelete: true,
        },
      },
    ]);
  });

  it('disables the test in the form while it has unsaved changes', async () => {
    renderPage([stored]);
    fireEvent.click(await screen.findByRole('button', { name: 'Edit: Sonarr' }));
    const form = screen.getByRole('form', { name: 'Edit Sonarr' });
    const test = within(form).getByRole<HTMLButtonElement>('button', { name: 'Test connection: Sonarr' });
    expect(test.disabled).toBe(false);
    type('URL', 'http://sonarr:9999', form);
    expect(test.disabled).toBe(true);
    expect(within(form).getByText('Save first: the test uses the stored values.')).toBeDefined();
    type('URL', 'http://sonarr:8989', form);
    expect(test.disabled).toBe(false);
  });
});

describe('connection test', () => {
  const success: ArrTestResult = {
    success: true,
    code: null,
    message: null,
    appName: 'Sonarr',
    version: '4.0.11.2680',
    rootFolders: [
      { path: '/tv', accessible: true, localPath: '/media/tv', localExists: true },
      { path: '/anime', accessible: true, localPath: null, localExists: false },
      { path: '/kids', accessible: false, localPath: '/media/kids', localExists: false },
    ],
    qualityProfiles: [],
    tags: [],
    ownership: null,
  };

  it('locks the button while the test runs and then shows version and root folders with their markers', async () => {
    let answer: (response: Response) => void = () => undefined;
    const pending = new Promise<Response>((resolve) => {
      answer = resolve;
    });
    const { calls } = renderPage([instance()], (call) => (call.path === '/api/v1/integrations/arr/arr-1/test' ? pending : undefined));
    fireEvent.click(await screen.findByRole('button', { name: 'Test connection: Sonarr' }));

    const running = await screen.findByRole<HTMLButtonElement>('button', { name: 'Testing connection: Sonarr' });
    expect(running.disabled).toBe(true);
    expect(running.getAttribute('aria-busy')).toBe('true');
    expect(running.textContent).toBe('Testing \u2026');
    answer(json(success));

    expect(await screen.findByText('Connected: Sonarr 4.0.11.2680')).toBeDefined();
    const rows = within(screen.getByRole('table', { name: 'Root folders' }))
      .getAllByRole('row')
      .slice(1)
      .map((row) => Array.from((row as HTMLTableRowElement).cells, (cell) => cell.textContent));
    expect(rows).toEqual([
      ['/tv', 'Yes', '/media/tv', 'Yes'],
      ['/anime', 'Yes', 'No mapping', '-'],
      ['/kids', 'Not accessible', '/media/kids', 'Missing'],
    ]);
    expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Test connection: Sonarr' }).disabled).toBe(false);
    expect(writes(calls)).toEqual([{ method: 'POST', path: '/api/v1/integrations/arr/arr-1/test', body: undefined }]);
  });

  it('shows the text of a failure code', async () => {
    renderPage([instance()], (call) =>
      call.path.endsWith('/test') ? json({ success: false, code: 'arr.unauthorized', message: 'HTTP 401', appName: null, version: null, rootFolders: [] }) : undefined,
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Test connection: Sonarr' }));
    expect(await screen.findByText('The *arr instance rejects the API key.')).toBeDefined();
    expect(screen.queryByText('HTTP 401')).toBeNull();
  });

  it('names the app and version found on a kind mismatch', async () => {
    renderPage([instance()], (call) =>
      call.path.endsWith('/test') ? json({ success: false, code: 'arr.kind_mismatch', message: 'x', appName: 'Radarr', version: '5.2.6', rootFolders: [] }) : undefined,
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Test connection: Sonarr' }));
    expect(await screen.findByText('The instance is of a different kind than given.')).toBeDefined();
    expect(screen.getByText('Found: Radarr 5.2.6')).toBeDefined();
  });

  it('drops the result of a card when its edit form opens', async () => {
    renderPage([instance()], (call) => (call.path.endsWith('/test') ? json(success) : undefined));
    fireEvent.click(await screen.findByRole('button', { name: 'Test connection: Sonarr' }));
    expect(await screen.findByText('Connected: Sonarr 4.0.11.2680')).toBeDefined();
    fireEvent.click(screen.getByRole('button', { name: 'Edit: Sonarr' }));
    expect(screen.queryByText('Connected: Sonarr 4.0.11.2680')).toBeNull();
  });
});

describe('renew and delete', () => {
  it('renews only after the confirmation and then shows the new secret', async () => {
    const { calls } = renderPage([instance()], (call) =>
      call.path === '/api/v1/integrations/arr/arr-1/webhook-secret' ? json({ webhookSecret: 'whs_new_456' }) : undefined,
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Renew secret: Sonarr' }));
    expect(screen.getByText('The old webhook secret stops working at once.')).toBeDefined();
    expect(writes(calls)).toEqual([]);
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(writes(calls)).toEqual([]);

    fireEvent.click(screen.getByRole('button', { name: 'Renew secret: Sonarr' }));
    fireEvent.click(screen.getByRole('button', { name: 'Renew secret of Sonarr' }));
    const panel = await screen.findByRole('region', { name: 'Webhook for Sonarr' });
    expect(within(panel).getByLabelText<HTMLInputElement>('Webhook secret').value).toBe('whs_new_456');
    expect(within(panel).getByLabelText<HTMLInputElement>('Webhook URL').value).toBe(`${window.location.origin}/snug/api/v1/hooks/arr/arr-1`);
    expect(writes(calls)).toEqual([{ method: 'POST', path: '/api/v1/integrations/arr/arr-1/webhook-secret', body: undefined }]);
  });

  it('shows the arr.instance_busy text in the card when a cleanup run still deletes through the instance', async () => {
    renderPage([instance()], (call) => (call.method === 'DELETE' ? problem('arr.instance_busy', 409) : undefined));
    const card = await screen.findByRole('article', { name: 'Sonarr' });
    expect(look(within(card).getByRole('button', { name: 'Delete: Sonarr' }))).toEqual(['', iconPaths.trash]);
    fireEvent.click(within(card).getByRole('button', { name: 'Delete: Sonarr' }));
    fireEvent.click(within(card).getByRole('button', { name: 'Delete Sonarr for good' }));
    expect((await within(card).findByRole('alert')).textContent).toBe('A cleanup run is still deleting files through this instance. Delete it once the run is done.');
    expect(screen.queryByText('server text')).toBeNull();
  });

  it('removes the card after a 204', async () => {
    let list = [instance()];
    const api = fakeApi([], (call) => {
      if (call.method === 'GET' && call.path === '/api/v1/integrations/arr') return json(list);
      if (call.method === 'DELETE') {
        list = [];
        return new Response(null, { status: 204 });
      }
      return undefined;
    });
    renderComponent(AdminIntegrationsPage, servicesFor(api.fetch), newClient());
    fireEvent.click(await screen.findByRole('button', { name: 'Delete: Sonarr' }));
    fireEvent.click(screen.getByRole('button', { name: 'Delete Sonarr for good' }));
    expect(await screen.findByText('No Sonarr or Radarr instance yet.')).toBeDefined();
    expect(writes(api.calls)).toEqual([{ method: 'DELETE', path: '/api/v1/integrations/arr/arr-1', body: undefined }]);
  });
});

describe('addon for Sonarr and Radarr off', () => {
  const offText = 'The addon for Sonarr and Radarr is disabled or missing. Enable it under Addons to use the instances and request targets again. They are kept until then.';
  const listPath = '/api/v1/integrations/arr';

  it('says so for addon.not_found instead of an error, offers no new instance and keeps the YouTube card', async () => {
    renderPage([], (call) => (call.path === listPath ? problem('addon.not_found', 404) : undefined));
    expect(await screen.findByText(offText)).toBeDefined();
    expect(await screen.findByRole('form', { name: 'YouTube' })).toBeDefined();
    expect(screen.queryByRole('alert')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Add instance' })).toBeNull();
    expect(screen.queryByText('No Sonarr or Radarr instance yet.')).toBeNull();
  });

  it('another error of the list stays an error', async () => {
    renderPage([], (call) => (call.path === listPath ? problem('server.internal_error', 500) : undefined));
    expect((await screen.findByRole('alert')).textContent).toBe('An error occurred on the server.');
    expect(screen.getByRole('button', { name: 'Add instance' })).toBeDefined();
    expect(screen.queryByText(offText)).toBeNull();
  });

  it.each([
    ['the connection test', () => { fireEvent.click(screen.getByRole('button', { name: 'Test connection: Sonarr' })); }],
    [
      'a secret renewal',
      () => {
        fireEvent.click(screen.getByRole('button', { name: 'Renew secret: Sonarr' }));
        fireEvent.click(screen.getByRole('button', { name: 'Renew secret of Sonarr' }));
      },
    ],
    [
      'a save',
      () => {
        fireEvent.click(screen.getByRole('button', { name: 'Edit: Sonarr' }));
        type('Name', 'Sonarr 2');
        fireEvent.click(screen.getByRole('button', { name: 'Save' }));
      },
    ],
  ])('an open page changes to the off state when %s is refused with addon.not_found', async (_, act) => {
    let off = false;
    renderPage([instance()], (call) => {
      if (call.method !== 'GET') off = true;
      return off && call.path.startsWith(listPath) ? problem('addon.not_found', 404) : undefined;
    });
    await screen.findByRole('article', { name: 'Sonarr' });
    act();
    expect(await screen.findByText(offText)).toBeDefined();
    expect(screen.queryByRole('article', { name: 'Sonarr' })).toBeNull();
    expect(screen.queryByRole('form', { name: 'Edit Sonarr' })).toBeNull();
    expect(screen.queryByRole('alert')).toBeNull();
  });
});

describe('admin guard', () => {
  it('lists the page in the admin navigation for admins only, at 70', () => {
    expect(integrations.nav.map((entry) => [entry.order, entry.group, entry.visible])).toEqual([[70, 'admin', 'admin']]);
  });

  const routeComponent = integrations.routes[0].options.component as RouteComponent;

  it('shows a signed-in non-admin no page content', async () => {
    const api = fakeApi([instance()]);
    renderComponent(routeComponent, servicesFor(api.fetch, user), newClient());
    expect(await screen.findByText('This page is for admins only.')).toBeDefined();
    expect(screen.queryByRole('heading', { name: 'Integrations' })).toBeNull();
    expect(api.calls).toEqual([]);
  });

  it('shows the page to an admin', async () => {
    const api = fakeApi([instance()]);
    renderComponent(routeComponent, servicesFor(api.fetch), newClient());
    expect(await screen.findByRole('heading', { name: 'Integrations' })).toBeDefined();
    await waitFor(() => {
      expect(screen.getByRole('article', { name: 'Sonarr' })).toBeDefined();
    });
  });
});

function target(over: Partial<ArrRequestTargetView> = {}): ArrRequestTargetView {
  return {
    id: 't-hd',
    instanceId: 'arr-r',
    kind: 'radarr',
    name: 'HD',
    is4K: false,
    isDefault: false,
    qualityProfileId: 4,
    rootFolderPath: '/movies',
    tags: [],
    minimumAvailability: 'released',
    seriesType: null,
    seasonFolders: null,
    animeQualityProfileId: null,
    animeRootFolderPath: null,
    animeTags: [],
    searchOnAdd: true,
    tagRequestsWithUser: false,
    version: 7,
    warnings: [],
    createdAt: '2026-12-07T00:00:00Z',
    ...over,
  };
}

const radarr = (over: Partial<ArrInstanceView> = {}) => instance({ id: 'arr-r', kind: 'radarr', name: 'Radarr', baseUrl: 'http://radarr:7878', ...over });

const tested: ArrTestResult = {
  success: true,
  code: null,
  message: null,
  appName: 'Radarr',
  version: '5.2.6',
  rootFolders: [
    { path: '/movies', accessible: true, localPath: '/media/movies', localExists: true },
    { path: '/movies-uhd', accessible: true, localPath: '/media/movies-uhd', localExists: true },
  ],
  qualityProfiles: [
    { id: 4, name: 'HD-1080p' },
    { id: 5, name: 'Ultra-HD' },
  ],
  tags: [
    { id: 3, label: 'kids' },
    { id: 8, label: 'request' },
  ],
  ownership: { entries: 3, underLibraries: 2, unmapped: 1 },
};

const optionTexts = (select: HTMLElement) => within(select).getAllByRole('option').map((o) => o.textContent);

async function openTargets(name: string) {
  fireEvent.click(await screen.findByRole('button', { name: `Edit: ${name}` }));
  return { form: screen.getByRole('form', { name: `Edit ${name}` }), section: screen.getByRole('region', { name: 'Request targets' }) };
}

describe('instance cards and default banners', () => {
  it('shows badges per card and warns about a kind without a standard default, with an info for a missing 4K default', async () => {
    renderPage([
      radarr({ targets: [target({ isDefault: true })] }),
      radarr({ id: 'arr-r4', name: 'Radarr 4K', baseUrl: 'http://radarr4k:7878', targets: [target({ id: 't-uhd', instanceId: 'arr-r4', name: 'UHD', is4K: true })] }),
      instance(),
    ]);
    const tagsOf = (card: HTMLElement) => Array.from(card.querySelectorAll('.arr-card-head .tag'), (tag) => tag.textContent);
    const hd = await screen.findByRole('article', { name: 'Radarr' });
    expect(tagsOf(hd)).toEqual(['Standard (Default)']);
    expect(within(hd).getByRole('list', { name: 'Request targets' }).textContent).toBe('HD Standard (Default)');
    expect(within(hd).getByText('http://radarr:7878')).toBeDefined();
    expect(tagsOf(screen.getByRole('article', { name: 'Radarr 4K' }))).toEqual(['4K']);
    expect(tagsOf(screen.getByRole('article', { name: 'Sonarr' }))).toEqual(['No request target']);
    expect(screen.getByRole('alert').textContent).toBe(
      'Sonarr has no default request target for standard quality, so requests have nowhere to go yet. Add a target and make it the default.',
    );
    expect(screen.getByRole('status').textContent).toBe('Radarr has 4K request targets, but none is the 4K default. 4K requests have nowhere to go until one is.');
  });

  it('shows no banner when every kind with instances has its defaults', async () => {
    renderPage([radarr({ targets: [target({ isDefault: true }), target({ id: 't-uhd', name: 'UHD', is4K: true, isDefault: true })] })]);
    const card = await screen.findByRole('article', { name: 'Radarr' });
    expect(Array.from(card.querySelectorAll('.arr-card-head .tag'), (tag) => tag.textContent)).toEqual(['Standard (Default)', '4K (Default)']);
    expect(screen.queryByRole('alert')).toBeNull();
    expect(screen.queryByRole('status')).toBeNull();
  });
});

describe('request target editor', () => {
  it('keeps profile, root folder and tags disabled until a successful test, then sends the chosen values', async () => {
    let list = [radarr()];
    const { calls } = renderPage([], (call) => {
      if (call.method === 'GET' && call.path === '/api/v1/integrations/arr') return json(list);
      if (call.path === '/api/v1/integrations/arr/arr-r/test') return json(tested);
      if (call.method === 'POST' && call.path === '/api/v1/integrations/arr/arr-r/targets') {
        const created = target({ id: 't-new', name: 'Kids HD', isDefault: true, tags: [3] });
        list = [radarr({ targets: [created] })];
        return json(created, 201);
      }
      return undefined;
    });
    const { form, section } = await openTargets('Radarr');
    expect(within(section).getByText('No request target yet.')).toBeDefined();
    fireEvent.click(within(section).getByRole('button', { name: 'Add request target' }));
    const editor = within(section).getByRole('form', { name: 'New request target' });
    expect(within(editor).getByLabelText<HTMLSelectElement>('Quality profile').disabled).toBe(true);
    expect(within(editor).getByLabelText<HTMLSelectElement>('Root folder').disabled).toBe(true);
    expect(within(editor).getByRole<HTMLFieldSetElement>('group', { name: 'Tags' }).disabled).toBe(true);
    expect(within(editor).getByText('Test the connection to choose quality profile, root folder and tags.')).toBeDefined();
    expect(within(editor).getByLabelText<HTMLSelectElement>('Minimum availability').value).toBe('released');
    expect(within(editor).queryByLabelText('Series type')).toBeNull();
    expect(within(editor).queryByLabelText('Quality profile for anime')).toBeNull();

    fireEvent.click(within(form).getByRole('button', { name: 'Test connection: Radarr' }));
    await waitFor(() => {
      expect(within(editor).getByLabelText<HTMLSelectElement>('Quality profile').disabled).toBe(false);
    });
    expect(within(editor).queryByText('Test the connection to choose quality profile, root folder and tags.')).toBeNull();
    expect(optionTexts(within(editor).getByLabelText('Quality profile'))).toEqual(['Choose …', 'HD-1080p', 'Ultra-HD']);
    expect(optionTexts(within(editor).getByLabelText('Root folder'))).toEqual(['Choose …', '/movies', '/movies-uhd']);
    type('Target name', ' Kids HD ', editor);
    fireEvent.change(within(editor).getByLabelText('Quality profile'), { target: { value: '4' } });
    fireEvent.change(within(editor).getByLabelText('Root folder'), { target: { value: '/movies' } });
    fireEvent.click(within(editor).getByRole('checkbox', { name: 'kids' }));
    fireEvent.change(within(editor).getByLabelText('Minimum availability'), { target: { value: 'inCinemas' } });
    fireEvent.click(within(editor).getByRole('checkbox', { name: 'Default for this quality' }));
    fireEvent.click(within(editor).getByRole('button', { name: 'Save request target' }));

    expect(await within(section).findByText('Kids HD')).toBeDefined();
    expect(within(section).queryByRole('form', { name: 'New request target' })).toBeNull();
    expect(writes(calls).filter((c) => c.path.endsWith('/targets'))).toEqual([
      {
        method: 'POST',
        path: '/api/v1/integrations/arr/arr-r/targets',
        body: {
          name: 'Kids HD',
          is4K: false,
          isDefault: true,
          qualityProfileId: 4,
          rootFolderPath: '/movies',
          tags: [3],
          minimumAvailability: 'inCinemas',
          seriesType: null,
          seasonFolders: null,
          animeQualityProfileId: null,
          animeRootFolderPath: null,
          animeTags: null,
          searchOnAdd: true,
          tagRequestsWithUser: false,
          version: null,
        },
      },
    ]);
  });

  it('a failed test leaves the dropdowns disabled', async () => {
    renderPage([radarr()], (call) =>
      call.path.endsWith('/test') ? json({ ...tested, success: false, code: 'arr.unauthorized', qualityProfiles: [], tags: [], rootFolders: [] }) : undefined,
    );
    const { form, section } = await openTargets('Radarr');
    fireEvent.click(within(section).getByRole('button', { name: 'Add request target' }));
    fireEvent.click(within(form).getByRole('button', { name: 'Test connection: Radarr' }));
    expect(await within(form).findByText('The *arr instance rejects the API key.')).toBeDefined();
    expect(within(section).getByLabelText<HTMLSelectElement>('Quality profile').disabled).toBe(true);
  });

  it('checks name, profile and root folder locally with the API texts and sends nothing', async () => {
    const { calls } = renderPage([radarr()]);
    const { section } = await openTargets('Radarr');
    fireEvent.click(within(section).getByRole('button', { name: 'Add request target' }));
    const editor = within(section).getByRole('form', { name: 'New request target' });
    expect(within(editor).queryByText('The name must be 1 to 200 characters long.')).toBeNull();
    fireEvent.click(within(editor).getByRole('button', { name: 'Save request target' }));
    const errorOf = (label: string) => within(editor).getByLabelText(label).closest('.field')?.querySelector('.error')?.textContent;
    expect(errorOf('Target name')).toBe('The name must be 1 to 200 characters long.');
    expect(errorOf('Quality profile')).toBe('The instance does not know this quality profile. Test the connection and choose again.');
    expect(errorOf('Root folder')).toBe('The instance does not know this root folder. Test the connection and choose again.');
    expect(writes(calls)).toEqual([]);
  });

  it('says that the instance keeps one quality per title when it gets a target of the second quality', async () => {
    renderPage([radarr({ targets: [target({ isDefault: true })] })]);
    const { section } = await openTargets('Radarr');
    expect(look(within(section).getByRole('button', { name: 'Edit request target: HD' }))).toEqual(['', iconPaths.edit]);
    expect(look(within(section).getByRole('button', { name: 'Delete request target: HD' }))).toEqual(['', iconPaths.trash]);
    fireEvent.click(within(section).getByRole('button', { name: 'Add request target' }));
    const editor = within(section).getByRole('form', { name: 'New request target' });
    expect(within(editor).queryByRole('note')).toBeNull();
    fireEvent.change(within(editor).getByLabelText('Quality'), { target: { value: '4k' } });
    expect(within(editor).getByRole('note').textContent).toBe(
      'This instance already has a Standard target. It keeps only one quality of a title at a time: a request in the other quality for a title it already has changes that title’s quality profile.',
    );
  });

  it('edits a Sonarr target with its version and its series fields, and shows arr.target_name_taken at the name', async () => {
    const stored = target({
      id: 't-tv',
      instanceId: 'arr-1',
      kind: 'sonarr',
      name: 'TV',
      isDefault: true,
      qualityProfileId: 9,
      rootFolderPath: '/tv',
      tags: [8],
      minimumAvailability: null,
      seriesType: 'standard',
      seasonFolders: true,
      animeQualityProfileId: 5,
      version: 12,
    });
    const { calls } = renderPage([instance({ targets: [stored] })], (call) => (call.method === 'PUT' ? problem('arr.target_name_taken', 409) : undefined));
    const { section } = await openTargets('Sonarr');
    fireEvent.click(within(section).getByRole('button', { name: 'Edit request target: TV' }));
    const editor = within(section).getByRole('form', { name: 'Edit request target TV' });
    const profile = within(editor).getByLabelText<HTMLSelectElement>('Quality profile');
    expect(profile.disabled).toBe(true);
    expect(profile.value).toBe('9');
    expect(optionTexts(within(editor).getByLabelText('Quality profile for anime'))).toEqual(['Same as above', '5']);
    expect(within(editor).queryByLabelText('Minimum availability')).toBeNull();
    type('Target name', 'Anime', editor);
    fireEvent.change(within(editor).getByLabelText('Series type'), { target: { value: 'anime' } });
    fireEvent.click(within(editor).getByRole('checkbox', { name: 'Season folders' }));
    expect(within(editor).getByRole<HTMLInputElement>('checkbox', { name: 'Tag requests with the user' }).checked).toBe(false);
    fireEvent.click(within(editor).getByRole('checkbox', { name: 'Tag requests with the user' }));
    fireEvent.click(within(editor).getByRole('button', { name: 'Save request target' }));

    const alert = await within(editor).findByRole('alert');
    expect(alert.textContent).toBe('This instance already has a request target with this name.');
    expect(alert.closest('.field')?.querySelector('input')).toBe(within(editor).getByLabelText('Target name'));
    expect(writes(calls)).toEqual([
      {
        method: 'PUT',
        path: '/api/v1/integrations/arr/targets/t-tv',
        body: {
          name: 'Anime',
          is4K: false,
          isDefault: true,
          qualityProfileId: 9,
          rootFolderPath: '/tv',
          tags: [8],
          minimumAvailability: null,
          seriesType: 'anime',
          seasonFolders: false,
          animeQualityProfileId: 5,
          animeRootFolderPath: null,
          animeTags: [],
          searchOnAdd: true,
          tagRequestsWithUser: true,
          version: 12,
        },
      },
    ]);
  });

  it('deletes a target after the confirmation and shows the root folder warning of a target', async () => {
    let list = [radarr({ targets: [target({ warnings: ['arr.target_root_outside_libraries'] })] })];
    const { calls } = renderPage([], (call) => {
      if (call.method === 'GET' && call.path === '/api/v1/integrations/arr') return json(list);
      if (call.method === 'DELETE') {
        list = [radarr()];
        return new Response(null, { status: 204 });
      }
      return undefined;
    });
    const { section } = await openTargets('Radarr');
    expect(within(section).getByText('The root folder lies in no library folder: Snugshelf will not find what lands there.')).toBeDefined();
    fireEvent.click(within(section).getByRole('button', { name: 'Delete request target: HD' }));
    expect(writes(calls)).toEqual([]);
    fireEvent.click(within(section).getByRole('button', { name: 'Delete request target HD for good' }));
    expect(await within(section).findByText('No request target yet.')).toBeDefined();
    expect(writes(calls)).toEqual([{ method: 'DELETE', path: '/api/v1/integrations/arr/targets/t-hd', body: undefined }]);
  });

  it('a new instance offers targets only after saving', async () => {
    renderPage([]);
    fireEvent.click(await screen.findByRole('button', { name: 'Add instance' }));
    expect(screen.getByText('Request targets can be added once the instance is saved.')).toBeDefined();
    expect(screen.queryByRole('button', { name: 'Add request target' })).toBeNull();
  });
});

describe('ownership summary in the test result', () => {
  it('shows entries, entries under a library folder and unmapped ones, with a hint for the unmapped', async () => {
    renderPage([radarr()], (call) => (call.path.endsWith('/test') ? json(tested) : undefined));
    fireEvent.click(await screen.findByRole('button', { name: 'Test connection: Radarr' }));
    const table = await screen.findByRole('table', { name: 'Entries' });
    expect(within(table).getAllByRole('row').map((row) => row.textContent)).toEqual(['Entries in total3', 'Under a library folder2', 'Outside the libraries or without a fitting path mapping1']);
    expect(screen.getByText('Snugshelf cannot match these entries to a file. If they belong to a library, add the missing path mapping. While such an entry has the same id as a title, the title\'s owner stays unknown and rules through *arr do not act on it.')).toBeDefined();
  });

  it('no hint when every entry has a mapping', async () => {
    renderPage([radarr()], (call) => (call.path.endsWith('/test') ? json({ ...tested, ownership: { entries: 2, underLibraries: 2, unmapped: 0 } }) : undefined));
    fireEvent.click(await screen.findByRole('button', { name: 'Test connection: Radarr' }));
    expect(await screen.findByRole('table', { name: 'Entries' })).toBeDefined();
    expect(screen.queryByText('Snugshelf cannot match these entries to a file. If they belong to a library, add the missing path mapping. While such an entry has the same id as a title, the title\'s owner stays unknown and rules through *arr do not act on it.')).toBeNull();
  });
});
