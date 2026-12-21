import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider, useParams, useSearch } from '@tanstack/react-router';
import { render } from '@testing-library/react';
import type { ReactNode } from 'react';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import type { ServerEvent } from '../events/sse';
import { parseAdminContentSearch } from './adminContentSearch';
import { allLibraryTypes, allMetadataProviders, withLibraryTypes } from '../ui/testLibraryTypes';
import type { MetadataProviderView } from './providers';

export interface Call {
  readonly method: string;
  readonly path: string;
  readonly query: Record<string, string>;
  readonly body: unknown;
}

export const json = (body: unknown, status = 200) =>
  new Response(status === 204 ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

export const problem = (status: number, code: string) =>
  new Response(JSON.stringify({ status, code, title: code }), { status, headers: { 'Content-Type': 'application/problem+json' } });

export type Handler = (call: Call) => Response | undefined;

export interface Harness {
  readonly calls: Call[];
  readonly emit: (type: string, data: unknown) => void;
  readonly location: () => { readonly pathname: string; readonly search: Record<string, unknown> };
}

function ItemStub() {
  const { id } = useParams({ strict: false });
  return <p>Item page {id}</p>;
}

/**
 * Renders `page` (given the parsed search) at `/admin/content` under a memory router with an item stub at `/item/$id`;
 * the fake API answers through `handler`, else 404; library types and metadata providers (`providers`) come from the
 * test fixtures. Every call is recorded, `emit` delivers a server event.
 */
export function renderMetadata(
  page: (search: ReturnType<typeof parseAdminContentSearch>) => ReactNode,
  options: { readonly path?: string; readonly handler?: Handler; readonly role?: 'user' | 'admin'; readonly providers?: readonly MetadataProviderView[] },
): Harness {
  const calls: Call[] = [];
  const listeners = new Set<(event: ServerEvent) => void>();
  const fetch = async (request: Request) => {
    const url = new URL(request.url);
    const text = request.method === 'GET' ? '' : await request.text();
    const call: Call = { method: request.method, path: url.pathname, query: Object.fromEntries(url.searchParams), body: text === '' ? null : (JSON.parse(text) as unknown) };
    calls.push(call);
    return options.handler?.(call) ?? problem(404, 'request.not_found');
  };
  const state: AuthState = { status: 'signedIn', userId: 'u1', role: options.role ?? 'admin', deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  const events = {
    subscribe: (listener: (event: ServerEvent) => void) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
  } as unknown as EventHub;
  const services: AppServices = { baseUrl: '/base', session, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryTypes(fetch, allLibraryTypes, options.providers ?? allMetadataProviders) }), events };
  const root = createRootRoute({ component: Outlet });
  const content = createRoute({
    getParentRoute: () => root,
    path: '/admin/content',
    validateSearch: parseAdminContentSearch,
    component: function Content() {
      return page(parseAdminContentSearch(useSearch({ strict: false })));
    },
  });
  const item = createRoute({ getParentRoute: () => root, path: '/item/$id', component: ItemStub });
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const router = createRouter({ routeTree: root.addChildren([content, item]), history: createMemoryHistory({ initialEntries: [options.path ?? '/admin/content'] }) });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={queryClient}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return {
    calls,
    emit: (type, data) => {
      for (const listener of listeners) listener({ id: undefined, type, data: JSON.stringify(data) });
    },
    location: () => ({ pathname: router.state.location.pathname, search: router.state.location.search }),
  };
}
