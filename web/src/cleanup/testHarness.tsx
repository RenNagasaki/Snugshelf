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

/* Gemockte API, Events und Router für die Komponententests des Bereichs (nur Tests importieren diese Datei). */
export const json = (body: unknown, status = 200) =>
  new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
export const problem = (code: string, status: number, extensions: object = {}) => json({ status, code, title: code, ...extensions }, status);

export type Handler = (request: Request, body: unknown) => Response | Promise<Response> | undefined;

export interface Call {
  readonly method: string;
  readonly path: string;
  readonly search: string;
  readonly body: unknown;
  readonly signal: AbortSignal;
}

export const route = (request: Request, method: string, path: string) => request.method === method && new URL(request.url).pathname === path;

export const admin: AuthState = { status: 'signedIn', userId: 'admin-1', role: 'admin', deviceId: 'd1' };
export const user: AuthState = { status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd2' };

/** Rendert `ui` unter einem Router (Links, Navigation), Antwort je Aufruf aus `handler`, sonst 501. */
export function setup(handler: Handler, ui: ReactNode, auth: AuthState = admin) {
  const calls: Call[] = [];
  const listeners = new Set<(event: ServerEvent) => void>();
  const fetch = async (request: Request) => {
    const url = new URL(request.url);
    const text = request.method === 'GET' ? '' : await request.text();
    const body: unknown = text === '' ? undefined : JSON.parse(text);
    calls.push({ method: request.method, path: url.pathname, search: url.search, body, signal: request.signal });
    const answer = await handler(request, body);
    return answer ?? json({ status: 501, code: 'request.not_implemented' }, 501);
  };
  const events = {
    subscribe: (listener: (event: ServerEvent) => void) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
  } as unknown as EventHub;
  const session = { subscribe: () => () => undefined, getState: () => auth } as unknown as AuthSession;
  const services: AppServices = { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryTypes(fetch) }), events };
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const root = createRootRoute({
    component: () => (
      <>
        {ui}
        <Outlet />
      </>
    ),
  });
  const router = createRouter({ routeTree: root, history: createMemoryHistory({ initialEntries: ['/'] }) });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={client}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  const send = (type: string, data: unknown) => {
    act(() => {
      for (const l of listeners) l({ id: undefined, type, data: JSON.stringify(data) });
    });
  };
  return { calls, send, client, router };
}
