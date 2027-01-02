import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render } from '@testing-library/react';
import type { ReactNode } from 'react';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import type { ServerEvent } from '../events/sse';
import type { ImportSourceItemView } from './matching';
import { withLibraryTypes } from '../ui/testLibraryTypes';

/* Gemockte API und Events für die Komponententests des Bereichs (nur Tests importieren diese Datei). */
export const json = (body: unknown, status = 200) =>
  new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
export const problem = (code: string, status: number) => json({ status, code, title: code }, status);

export type Handler = (request: Request, body: unknown) => Response | Promise<Response> | undefined;

export interface Call {
  readonly method: string;
  readonly path: string;
  readonly search: string;
  readonly body: unknown;
}

export const users = [
  { id: 'u1', name: 'anna', role: 'user', isGuest: false, disabled: false, disabledAt: null, createdAt: '', lastLoginAt: null, lastActivityAt: null },
  { id: 'u2', name: 'ben', role: 'user', isGuest: false, disabled: false, disabledAt: null, createdAt: '', lastLoginAt: null, lastActivityAt: null },
];
export const libraries = [{ id: 'lib-1', name: 'Movies', type: 'movies', deletingAt: null }, { id: 'lib-2', name: 'Shows', type: 'shows', deletingAt: null }];

/** Answers of a server with the Plex addon loaded. */
export const selfImportTypes = [{ type: 'plex', addonId: 'snugshelf.plex', labelKey: 'types.plex' }];
export const sourceTypes = [{ type: 'plex', addonId: 'snugshelf.plex', labelKey: 'types.plex', capabilities: ['selfImport'] }];

const signedIn = { status: 'signedIn', userId: 'u1', role: 'admin', deviceId: 'd1' } as const;

/** Gemockte API: Handler je Aufruf, sonst Benutzer und Bibliotheken, sonst 501 wie heute der Server. */
export function setup(handler: Handler, ui: ReactNode) {
  const calls: Call[] = [];
  const listeners = new Set<(event: ServerEvent) => void>();
  const fetch = async (request: Request) => {
    const url = new URL(request.url);
    const text = request.method === 'GET' ? '' : await request.text();
    const body: unknown = text === '' ? undefined : JSON.parse(text);
    calls.push({ method: request.method, path: url.pathname, search: url.search, body });
    const answer = await handler(request, body);
    if (answer !== undefined) return answer;
    if (url.pathname === '/api/v1/users') return json(users);
    if (url.pathname === '/api/v1/libraries') return json(libraries);
    if (url.pathname === '/api/v1/self-import/types') return json(selfImportTypes);
    if (url.pathname === '/api/v1/import/source-types') return json(sourceTypes);
    return problem('request.not_implemented', 501);
  };
  const events = {
    subscribe: (listener: (event: ServerEvent) => void) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
  } as unknown as EventHub;
  const services: AppServices = { baseUrl: '', session: { subscribe: () => () => undefined, getState: () => signedIn } as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryTypes(fetch) }), events };
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000 } } })}>{ui}</QueryClientProvider>
    </ServicesProvider>,
  );
  const send = (type: string, data: unknown) => {
    act(() => {
      for (const l of listeners) l({ id: undefined, type, data: JSON.stringify(data) });
    });
  };
  return { calls, send };
}

export const route = (request: Request, method: string, path: string) => request.method === method && new URL(request.url).pathname === path;

/** Quell-Item für Tests: Film „Omega“ 1999 in Quell-Bibliothek `1`, ungematcht, automatisch. */
export function sourceItem(id: string, patch: Partial<ImportSourceItemView> = {}): ImportSourceItemView {
  return {
    id,
    sourceItemKey: `key-${id}`,
    sourceLibraryKey: '1',
    kind: 'movie',
    status: 'unmatched',
    matchedBy: 'auto',
    itemId: null,
    title: 'Omega',
    year: 1999,
    sourcePath: '/data/movies/Omega (1999)/Omega (1999).mkv',
    externalIds: {},
    sourceChanged: false,
    missingSince: null,
    suggestions: [],
    ...patch,
  };
}
