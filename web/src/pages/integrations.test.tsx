import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider, type AnyRouter, type RouteComponent } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import type { ArrInstanceView, ArrTestResult } from '../integrations/arrInstances';
import * as integrations from '../routes/integrations';
import { AdminIntegrationsPage } from './integrations';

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
    libraryIds: [],
    createdAt: '2026-12-01T00:00:00Z',
    ...over,
  };
}

const libraries = [
  { id: 'lib-s', name: 'Shows' },
  { id: 'lib-m', name: 'Movies' },
];

/** Fake API: list and libraries by default, everything else from `handler`, recorded in `calls`. */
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
    if (call.method === 'GET' && path === '/api/v1/libraries') return json(libraries);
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
    expect(await screen.findByRole('row', { name: /^Sonarr/ })).toBeDefined();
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
    fireEvent.click(await screen.findByRole('button', { name: 'Edit: Sonarr' }));
    const form = screen.getByRole('form', { name: 'Edit Sonarr' });
    expect(within(form).getByLabelText<HTMLSelectElement>('Kind').disabled).toBe(true);
    expect(within(form).getByText('Leave empty to keep the stored API key.')).toBeDefined();
    type('Name', 'Sonarr 4K', form);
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

  it('drops the result of a row when its edit form opens', async () => {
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

  it('names the linked libraries when the server refuses with arr.instance_in_use', async () => {
    renderPage([instance({ libraryIds: ['lib-s'] })], (call) => (call.method === 'DELETE' ? problem('arr.instance_in_use', 409) : undefined));
    const row = await screen.findByRole('row', { name: /^Sonarr/ });
    expect(await within(row).findByRole('link', { name: 'Shows' })).toBeDefined();
    fireEvent.click(within(row).getByRole('button', { name: 'Delete: Sonarr' }));
    fireEvent.click(within(row).getByRole('button', { name: 'Delete Sonarr for good' }));
    expect((await within(row).findByRole('alert')).textContent).toBe('Libraries still use this instance. Unlink the libraries first.');
    expect(within(row).getByText('Linked libraries: Shows')).toBeDefined();
  });

  it('removes the row after a 204', async () => {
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
      expect(screen.getByRole('row', { name: /^Sonarr/ })).toBeDefined();
    });
  });
});
