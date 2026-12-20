import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router';
import { act, render } from '@testing-library/react';
import type { ReactNode } from 'react';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import type { ServerEvent } from '../events/sse';
import { withLibraryTypes } from '../ui/testLibraryTypes';

/* Fake API, events and router for the component tests of the area (only tests import this file). */
export const json = (body: unknown, status = 200) =>
  new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
export const problem = (code: string, status: number, extensions: object = {}) =>
  new Response(JSON.stringify({ status, code, title: code, ...extensions }), { status, headers: { 'Content-Type': 'application/problem+json' } });

export interface Call {
  readonly method: string;
  readonly path: string;
  readonly query: URLSearchParams;
  readonly contentType: string | null;
  /** JSON bodies parsed, other bodies as text. */
  readonly body: unknown;
}

export type Handler = (call: Call) => Response | Promise<Response> | undefined;

export const route = (call: Call, method: string, path: string) => call.method === method && call.path === path;

/** Visible text and drawn path of an icon button, compared against `{ text: '', d: iconPaths.<name> }`. */
export const iconShape = (element: Element) => ({ text: element.textContent, d: element.querySelector('path')?.getAttribute('d') });

export const admin: AuthState = { status: 'signedIn', userId: 'admin-1', role: 'admin', deviceId: 'd1' };
export const user: AuthState = { status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd2' };

/** Services with a recording fetch (answer from `handler`, otherwise 501) and an event hub tests can send through. */
export function fakeServices(handler: Handler, auth: AuthState = user) {
  const calls: Call[] = [];
  const listeners = new Set<(event: ServerEvent) => void>();
  const fetch = async (request: Request) => {
    const url = new URL(request.url);
    const contentType = request.headers.get('content-type');
    const text = request.method === 'GET' ? '' : await request.text();
    const body: unknown = text === '' ? undefined : contentType?.includes('json') === true ? JSON.parse(text) : text;
    const call: Call = { method: request.method, path: url.pathname, query: url.searchParams, contentType, body };
    calls.push(call);
    return (await handler(call)) ?? problem('request.not_implemented', 501);
  };
  const events = {
    subscribe: (listener: (event: ServerEvent) => void) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
  } as unknown as EventHub;
  const session = { subscribe: () => () => undefined, getState: () => auth } as unknown as AuthSession;
  const services: AppServices = { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryTypes(fetch) }), events };
  const send = (type: string, data: unknown) => {
    act(() => {
      for (const listener of listeners) listener({ id: undefined, type, data: JSON.stringify(data) });
    });
  };
  return { services, calls, send };
}

/** Query client like the app's (`main.tsx`: 30 s fresh) without retries. */
export const testQueryClient = () => new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000, refetchOnWindowFocus: false } } });

/** Renders `ui` under a router at `/`; `prefill` fills the cache before the first render. */
export function renderLiveTv(ui: ReactNode, options: { readonly handler: Handler; readonly auth?: AuthState; readonly prefill?: (client: QueryClient) => void }) {
  const fake = fakeServices(options.handler, options.auth);
  const client = testQueryClient();
  options.prefill?.(client);
  const root = createRootRoute({
    component: () => (
      <>
        {ui}
        <Outlet />
      </>
    ),
    notFoundComponent: () => null,
  });
  const router = createRouter({ routeTree: root, history: createMemoryHistory({ initialEntries: ['/'] }) });
  render(
    <ServicesProvider services={fake.services}>
      <QueryClientProvider client={client}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return { ...fake, client, router };
}
