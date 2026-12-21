import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { render } from '@testing-library/react';
import type { ReactNode } from 'react';
import { createApiClient, type UserView } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import type { ServerEvent } from '../events/sse';
import { collectSlots } from '../item/slots';
import { rootRoute } from '../routes/root';
import type { DiscoverTitleView, RequestRightsView, RequestView } from './model';

export interface Call {
  readonly method: string;
  readonly path: string;
  readonly search: string;
  readonly body: unknown;
}

export const json = (body: unknown, status = 200) =>
  new Response(status === 204 ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

export const problem = (status: number, code: string) =>
  new Response(JSON.stringify({ status, code, title: code }), { status, headers: { 'Content-Type': 'application/problem+json' } });

/** Path of the title detail `GET /discover/{kind}/{catalogueId}`. */
export const titlePath = (kind: string, id: string) => `/api/v1/discover/${kind}/${encodeURIComponent(id)}`;

export type Handler = (call: Call) => Response | Promise<Response> | undefined;

export interface Harness {
  readonly calls: Call[];
  readonly emit: (type: string, data: unknown) => void;
}

export function me(over: Partial<UserView> = {}): UserView {
  return {
    id: 'u1', name: 'alice', role: 'user', isGuest: false, disabled: false, disabledAt: null, createdAt: '2026-12-01T00:00:00Z',
    lastLoginAt: null, lastActivityAt: null, maxAge: null, unratedPolicy: 'show', canCreateChannels: false, canRequest: true,
    canRequest4K: false, canRequestAdvanced: false, autoApprove: false, autoApprove4K: false, ...over,
  };
}

export function rights(over: Partial<RequestRightsView> = {}): RequestRightsView {
  return {
    canRequest: true, canRequest4K: false, canRequestAdvanced: false, autoApprove: false, autoApprove4K: false, movieQuotaRemaining: null,
    showQuotaRemaining: null, hasDefaultTarget: true, hasDefault4KTarget: false, ...over,
  };
}

export function titleView(over: Partial<DiscoverTitleView> = {}): DiscoverTitleView {
  return {
    kind: 'movie', catalogueId: 'tmdb:603', title: 'The Matrix', year: 1999, overview: null, posterUrl: null, itemId: null, watchlist: false,
    availability: { standard: { state: 'none' }, uhd: { state: 'none' } }, seasons: [], rights: rights(), requestable: true, ...over,
  };
}

export function requestView(over: Partial<RequestView> = {}): RequestView {
  return {
    id: 'r1', userId: 'u1', userName: 'alice', kind: 'movie', catalogueId: 'tmdb:603', title: 'The Matrix', year: 1999, posterUrl: null, is4K: false,
    seasons: null, status: 'pending', targetId: 't1', targetName: 'Movies HD', targetFallback: false, qualityProfileId: null,
    rootFolderPath: null, tags: null, failureCode: null, decidedByUserId: null, decidedAt: null, declineReason: null,
    createdAt: '2026-12-07T10:00:00Z', sentAt: null, availableAt: null, progress: null, visibleToYou: true, version: 1, ...over,
  };
}

/**
 * Renders `Page` at `path` under a memory router with a fake API: `handler` answers first, then `routes` by GET path,
 * else 404. Every call is recorded with its JSON body; `emit` delivers a server event to the subscribers.
 */
export function renderWith(
  Page: () => ReactNode,
  options: { readonly path?: string; readonly routes?: Record<string, unknown>; readonly handler?: Handler; readonly role?: 'user' | 'admin'; readonly routePath?: string },
): Harness {
  const calls: Call[] = [];
  const listeners = new Set<(event: ServerEvent) => void>();
  const fetch = async (request: Request) => {
    const url = new URL(request.url);
    const text = request.method === 'GET' ? '' : await request.text();
    const call: Call = { method: request.method, path: url.pathname, search: url.search, body: text === '' ? null : (JSON.parse(text) as unknown) };
    calls.push(call);
    const answer = options.handler?.(call);
    if (answer !== undefined) return answer;
    const body = request.method === 'GET' ? options.routes?.[url.pathname] : undefined;
    return body === undefined ? problem(404, 'request.not_found') : json(body);
  };
  const role = options.role ?? 'user';
  const state: AuthState = { status: 'signedIn', userId: role === 'admin' ? 'admin-1' : 'u1', role, deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  const events = {
    subscribe: (listener: (event: ServerEvent) => void) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
  } as unknown as EventHub;
  const services: AppServices = { baseUrl: '/base', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
  const page = createRoute({ getParentRoute: () => rootRoute, path: options.routePath ?? '/', component: Page });
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const router = createRouter({
    routeTree: rootRoute.addChildren([page]),
    history: createMemoryHistory({ initialEntries: [options.path ?? '/'] }),
    context: { nav: [], slots: collectSlots([]), queryClient, services },
  });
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
  };
}

export const writes = (calls: readonly Call[]) => calls.filter((c) => c.method !== 'GET').map(({ method, path, body }) => ({ method, path, body }));

/** A response the test releases later, to look at the state while a call is pending. */
export function held(): { readonly response: Promise<Response>; readonly release: (response: Response) => void } {
  let release: (response: Response) => void = () => undefined;
  const response = new Promise<Response>((resolve) => {
    release = resolve;
  });
  return { response, release };
}
