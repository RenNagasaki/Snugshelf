import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { PlayerPage } from '../pages/player';
import type { ItemDetail } from '../ui/items';
import { PlayAction, isPlayable } from './PlayAction';
import { startProgressReporter, secondsToTicks, type ProgressReason } from './progress';

afterEach(() => {
  cleanup();
  vi.useRealTimers();
});

/** Ersatz für `document` und `window`: Listener je Ereignis, Takt über die Fake-Timer von vitest. */
function fakeEnvironment() {
  const listeners = new Map<string, Set<() => void>>();
  const target = {
    addEventListener: (type: string, fn: () => void) => {
      if (!listeners.has(type)) listeners.set(type, new Set());
      listeners.get(type)?.add(fn);
    },
    removeEventListener: (type: string, fn: () => void) => {
      listeners.get(type)?.delete(fn);
    },
  };
  const doc = { ...target, visibilityState: 'visible' as DocumentVisibilityState };
  const win = {
    ...target,
    setInterval: (fn: () => void, ms: number) => setInterval(fn, ms),
    clearInterval: (id: number) => {
      clearInterval(id);
    },
  };
  const fire = (type: string) => {
    for (const fn of listeners.get(type) ?? []) fn();
  };
  return { doc, win, fire, count: () => [...listeners.values()].reduce((n, set) => n + set.size, 0) };
}

const sessionView = { id: 's-1', itemId: 'item-1', mode: 'directPlay', state: 'active' };

describe('startProgressReporter', () => {
  it('Takt 10 s, hidden, visible und pagehide mit keepalive; stop meldet ab', async () => {
    vi.useFakeTimers();
    const env = fakeEnvironment();
    const sent: { url: string; body: unknown; keepalive: boolean; method: string }[] = [];
    const reasons: ProgressReason[] = [];
    let position = secondsToTicks(12.5);
    const reporter = startProgressReporter({
      fetch: async (request) => {
        sent.push({ url: request.url, body: await request.json(), keepalive: request.keepalive, method: request.method });
        return new Response(JSON.stringify(sessionView), { status: 200, headers: { 'Content-Type': 'application/json' } });
      },
      baseUrl: 'http://test/base',
      sessionId: 's-1',
      source: { positionTicks: () => position, paused: () => true },
      onSession: (_, reason) => reasons.push(reason),
      document: env.doc,
      window: env.win,
    });

    await vi.advanceTimersByTimeAsync(9_999);
    expect(sent).toHaveLength(0);
    await vi.advanceTimersByTimeAsync(1);
    expect(sent[0]).toEqual({ url: 'http://test/base/api/v1/sessions/s-1/progress', body: { positionTicks: 125_000_000, paused: true }, keepalive: false, method: 'POST' });

    position = secondsToTicks(20);
    env.doc.visibilityState = 'hidden';
    env.fire('visibilitychange');
    env.doc.visibilityState = 'visible';
    env.fire('visibilitychange');
    env.fire('pagehide');
    await vi.advanceTimersByTimeAsync(0);
    expect(sent.slice(1).map((s) => s.keepalive)).toEqual([false, false, true]);
    expect(reasons).toEqual(['interval', 'hidden', 'visible', 'pagehide']);

    reporter.stop();
    expect(env.count()).toBe(0);
    await vi.advanceTimersByTimeAsync(30_000);
    await reporter.report();
    expect(sent).toHaveLength(4);
  });

  it('Fehler gehen an onError (Antwort oder Netzfehler), der Takt läuft weiter', async () => {
    const env = fakeEnvironment();
    const errors: unknown[] = [];
    let fail: 'status' | 'network' = 'status';
    const reporter = startProgressReporter({
      fetch: () => (fail === 'status' ? Promise.resolve(new Response(null, { status: 404 })) : Promise.reject(new TypeError('offline'))),
      baseUrl: 'http://test',
      sessionId: 's-1',
      source: { positionTicks: () => 0, paused: () => false },
      onError: (error) => errors.push(error),
      document: env.doc,
      window: env.win,
    });
    await reporter.report();
    fail = 'network';
    await reporter.report();
    reporter.stop();
    expect((errors[0] as Response).status).toBe(404);
    expect(errors[1]).toBeInstanceOf(TypeError);
  });
});

function services(fetch: (request: Request) => Promise<Response>, auth: AuthState): AppServices {
  const session = { subscribe: () => () => undefined, getState: () => auth } as unknown as AuthSession;
  return { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events: { subscribe: () => () => undefined } as unknown as EventHub };
}

function renderRoutes(app: AppServices, path: string, content: (id: string) => ReactNode) {
  const root = createRootRoute({ component: () => <Outlet /> });
  const make = (p: string) =>
    createRoute({
      getParentRoute: () => root,
      path: p,
      component: () => <>{content('item-1')}</>,
    });
  const router = createRouter({
    routeTree: root.addChildren([make('/item/$id'), make('/play/$id')]),
    history: createMemoryHistory({ initialEntries: [path] }),
  });
  render(
    <ServicesProvider services={app}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return router;
}

const signedIn: AuthState = { status: 'signedIn', userId: 'u-1', role: 'user', deviceId: 'd-1' };
const item = (kind: ItemDetail['kind']) => ({ id: 'item-1', title: 'Big Buck Bunny', kind }) as unknown as ItemDetail;
const json = (body: unknown) => Promise.resolve(new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } }));

describe('PlayAction und PlayerPage', () => {
  beforeAll(async () => {
    await initI18n(['en']);
  });

  it('abspielbar sind Film und Episode', () => {
    expect(['movie', 'show', 'season', 'episode'].filter((k) => isPlayable(k as ItemDetail['kind']))).toEqual(['movie', 'episode']);
  });

  it('Knopf verlinkt auf /play/$id, nicht abgemeldet', async () => {
    renderRoutes(services(() => json({}), signedIn), '/item/item-1', () => <PlayAction item={item('movie')} />);
    expect((await screen.findByRole('link', { name: /Play/ })).getAttribute('href')).toBe('/play/item-1');
    cleanup();
    renderRoutes(services(() => json({}), { status: 'signedOut', revoked: false }), '/item/item-1', () => (
      <>
        <PlayAction item={item('movie')} />
        <span>loaded</span>
      </>
    ));
    await screen.findByText('loaded');
    expect(screen.queryByRole('link')).toBeNull();
  });

  it('Serie: Knopf fragt das Ziel ab und springt zur ersten ungesehenen Folge, ohne Ziel steht der Fehler da (D122)', async () => {
    const requests: string[] = [];
    let answer: Response = new Response(JSON.stringify({ itemId: 'e-5' }), { status: 200, headers: { 'Content-Type': 'application/json' } });
    const fetch = (request: Request) => {
      requests.push(new URL(request.url).pathname);
      return Promise.resolve(answer);
    };
    const router = renderRoutes(services(fetch, signedIn), '/item/item-1', () => <PlayAction item={item('show')} />);
    fireEvent.click(await screen.findByRole('button', { name: /Play/ }));
    await waitFor(() => {
      expect(router.state.location.pathname).toBe('/play/e-5');
    });
    expect(requests).toEqual(['/api/v1/items/item-1/play-target']);
    cleanup();

    answer = new Response(JSON.stringify({ code: 'item.nothing_to_play', status: 409, title: 'x' }), { status: 409, headers: { 'Content-Type': 'application/problem+json' } });
    const second = renderRoutes(services(fetch, signedIn), '/item/item-1', () => <PlayAction item={item('season')} />);
    fireEvent.click(await screen.findByRole('button', { name: /Play/ }));
    expect((await screen.findByRole('alert')).textContent).toContain('nothing to play');
    expect(second.state.location.pathname).toBe('/item/item-1');
  });

  it('Seite: Titel, decide mit Profil und UI-Sprache, Direct Play mit Untertitel, beim Verlassen letzter Progress und DELETE', async () => {
    const calls: { method: string; path: string; body: unknown }[] = [];
    const decision = {
      sessionId: 's-1',
      mode: 'directPlay',
      reasons: [],
      streamUrl: 'api/v1/files/f-1?st=tok',
      subtitles: [{ streamId: 't-1', language: 'en', url: 'api/v1/subtitles/t-1.vtt?st=tok', forced: false }],
      startPositionTicks: 0,
      audioTracks: [],
      subtitleTracks: [{ streamId: 't-1', language: 'en', title: 'SDH', codec: 'srt', channels: null, forced: false, default: false, image: false }],
      audioStreamId: null,
      subtitleStreamId: 't-1',
      subtitleBurned: false,
    };
    const fetch = async (request: Request) => {
      const path = new URL(request.url).pathname;
      const body: unknown = request.method === 'GET' || request.method === 'DELETE' ? undefined : await request.json();
      calls.push({ method: request.method, path, body });
      if (path === '/api/v1/system/info') return json({ stallSeconds: 10 });
      if (path === '/api/v1/playback/decide') return json(decision);
      if (path.startsWith('/api/v1/sessions/')) return json({ id: 's-1', itemId: 'item-1', mode: 'directPlay', state: 'active' });
      return json(item('movie'));
    };
    const base = services(fetch, signedIn);
    const app = { ...base, baseUrl: 'http://test', session: Object.assign(Object.create(base.session) as AuthSession, { fetch }) };
    const loadHls = vi.fn();
    renderRoutes(app, '/play/item-1', (id) => <PlayerPage id={id} loadHls={loadHls} />);
    expect(await screen.findByRole('heading', { name: 'Playing Big Buck Bunny' })).toBeDefined();
    expect(screen.getByRole('link', { name: 'Back to details' }).getAttribute('href')).toBe('/item/item-1');
    await screen.findByText('Playback: Direct Play');
    const decide = calls.find((c) => c.path === '/api/v1/playback/decide')?.body as Record<string, unknown>;
    expect(decide.itemId).toBe('item-1');
    expect(decide.uiLanguage).toBe('en');
    expect(decide.subtitleOff).toBe(false);
    expect(decide.deviceProfile).toBeDefined();
    expect('positionTicks' in decide).toBe(false);
    const video = document.querySelector('video');
    expect(video?.getAttribute('src')).toBe('http://test/api/v1/files/f-1?st=tok');
    expect(video?.hasAttribute('loop')).toBe(false);
    expect(video?.muted).toBe(false);
    expect(document.querySelector('track')?.getAttribute('src')).toBe('http://test/api/v1/subtitles/t-1.vtt?st=tok');
    expect(loadHls).not.toHaveBeenCalled();

    cleanup();
    await vi.waitFor(() => {
      expect(calls.filter((c) => c.method !== 'GET').map((c) => `${c.method} ${c.path}`)).toEqual([
        'POST /api/v1/playback/decide',
        'POST /api/v1/sessions/s-1/progress',
        'DELETE /api/v1/sessions/s-1',
      ]);
    });
  });
});
