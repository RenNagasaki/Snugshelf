import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { PlayerPage } from '../pages/player';
import { ItemSlotsContext, collectSlots, itemSlotProps, type ItemSlotProps } from '../item/slots';
import { iconPaths } from '../ui/icons';
import type { ItemCard, ItemDetail } from '../ui/items';
import { validatePlayerSearch } from '../routes/player';
import { CardPlayAction, PlayAction, isPlayable } from './PlayAction';
import { controlIcons } from './PlayerControls';
import { clampSeek, formatClock } from './mediaState';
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
const item = (kind: ItemDetail['kind']) => ({ id: 'item-1', title: 'Big Buck Bunny', externalIds: {}, kind }) as unknown as ItemDetail;
const json = (body: unknown) => Promise.resolve(new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } }));

describe('PlayAction und PlayerPage', () => {
  beforeAll(async () => {
    await initI18n(['en']);
  });

  it('abspielbar sind Film und Episode', () => {
    expect(['movie', 'show', 'season', 'episode'].filter((k) => isPlayable(k as ItemDetail['kind']))).toEqual(['movie', 'episode']);
  });

  const target = (over: Record<string, unknown> = {}) => ({
    itemId: 'item-1', seasonId: null, seasonNumber: null, episodeNumber: null, resume: false, positionTicks: 0, runtimeSeconds: 1200, openSeasonId: null, ...over,
  });
  const answer = (body: unknown, status = 200) =>
    new Response(JSON.stringify(body), { status, headers: { 'Content-Type': status === 200 ? 'application/json' : 'application/problem+json' } });
  const nothingToPlay = { code: 'item.nothing_to_play', status: 409, title: 'x', openSeasonId: 's-3' };
  const iconOf = (element: HTMLElement) => element.querySelector('path')?.getAttribute('d');

  it('movie without a position: link "Play" with icon and text on /play/$id, no "From start"; signed out nothing', async () => {
    renderRoutes(services(() => Promise.resolve(answer(target())), signedIn), '/item/item-1', () => <PlayAction {...itemSlotProps(item('movie'))} />);
    const play = await screen.findByRole('link', { name: 'Play' });
    expect([play.getAttribute('href'), play.className, play.textContent, iconOf(play)]).toEqual(['/play/item-1', 'play-action', 'Play', iconPaths.play]);
    expect(screen.queryByRole('link', { name: 'From start' })).toBeNull();
    cleanup();
    renderRoutes(services(() => Promise.resolve(answer(target())), { status: 'signedOut', revoked: false }), '/item/item-1', () => (
      <>
        <PlayAction {...itemSlotProps(item('movie'))} />
        <span>loaded</span>
      </>
    ));
    await screen.findByText('loaded');
    expect(screen.queryByRole('link')).toBeNull();
  });

  it('movie with a position: "Resume" with the resume icon and "From start" on /play/$id?start=0', async () => {
    const requests: string[] = [];
    const fetch = (request: Request) => {
      requests.push(new URL(request.url).pathname);
      return Promise.resolve(answer(target({ resume: true, positionTicks: 6_000_000_000 })));
    };
    renderRoutes(services(fetch, signedIn), '/item/item-1', () => <PlayAction {...itemSlotProps(item('movie'))} />);
    const resume = await screen.findByRole('link', { name: 'Resume' });
    expect([resume.getAttribute('href'), resume.textContent, iconOf(resume)]).toEqual(['/play/item-1', 'Resume', iconPaths.resume]);
    const fromStart = screen.getByRole('link', { name: 'From start' });
    expect([fromStart.getAttribute('href'), fromStart.className]).toEqual(['/play/item-1?start=0', 'button play-from-start']);
    expect(screen.queryByRole('link', { name: 'Play' })).toBeNull();
    expect(requests).toEqual(['/api/v1/items/item-1/play-target']);
  });

  it('a watched movie with a position left reads "Play" (resume is the server state)', async () => {
    renderRoutes(services(() => Promise.resolve(answer(target({ resume: false, positionTicks: 6_000_000_000 }))), signedIn), '/item/item-1', () => (
      <PlayAction {...itemSlotProps(item('movie'))} />
    ));
    expect((await screen.findByRole('link', { name: 'Play' })).getAttribute('href')).toBe('/play/item-1');
    expect(screen.queryByRole('link', { name: 'From start' })).toBeNull();
  });

  it('show: the button plays the target; resuming adds "From start" of the target episode', async () => {
    let body: unknown = target({ itemId: 'e-5' });
    const fetch = () => Promise.resolve(answer(body));
    const router = renderRoutes(services(fetch, signedIn), '/item/item-1', () => <PlayAction {...itemSlotProps(item('show'))} />);
    const play = await screen.findByRole('button', { name: 'Play' });
    expect([play.className, iconOf(play)]).toEqual(['play-action', iconPaths.play]);
    fireEvent.click(play);
    await waitFor(() => {
      expect(router.state.location.pathname).toBe('/play/e-5');
    });
    cleanup();

    body = target({ itemId: 'e-7', resume: true, positionTicks: 1 });
    renderRoutes(services(fetch, signedIn), '/item/item-1', () => <PlayAction {...itemSlotProps(item('show'))} />);
    expect(iconOf(await screen.findByRole('button', { name: 'Resume' }))).toBe(iconPaths.resume);
    expect(screen.getByRole('link', { name: 'From start' }).getAttribute('href')).toBe('/play/e-7?start=0');
  });

  it('season with nothing to play (409): "Play" asks again on click and shows the error, the page stays', async () => {
    const requests: string[] = [];
    const fetch = (request: Request) => {
      requests.push(new URL(request.url).pathname);
      return Promise.resolve(answer(nothingToPlay, 409));
    };
    const router = renderRoutes(services(fetch, signedIn), '/item/item-1', () => <PlayAction {...itemSlotProps(item('season'))} />);
    const play = await screen.findByRole('button', { name: 'Play' });
    await waitFor(() => {
      expect(requests).toHaveLength(1);
    });
    expect(screen.queryByRole('alert')).toBeNull();
    fireEvent.click(play);
    expect((await screen.findByRole('alert')).textContent).toContain('nothing to play');
    expect(router.state.location.pathname).toBe('/item/item-1');
    expect(requests).toEqual(['/api/v1/items/item-1/play-target', '/api/v1/items/item-1/play-target']);
    expect(screen.queryByRole('link', { name: 'From start' })).toBeNull();
  });

  it('the route keeps start only as 0 and a non-empty playlist', () => {
    expect([
      validatePlayerSearch({ start: 0 }),
      validatePlayerSearch({ start: '0' }),
      validatePlayerSearch({ start: 5 }),
      validatePlayerSearch({ start: 'x', playlist: '' }),
      validatePlayerSearch({ start: 0, playlist: 'p-1' }),
    ]).toEqual([{ start: 0 }, { start: 0 }, {}, {}, { playlist: 'p-1', start: 0 }]);
  });

  it('Karte: Abspielen als Symbol, Film als Link und Serie als Knopf, Name wie bisher', async () => {
    const card = (kind: ItemDetail['kind']) => ({ id: 'item-1', title: 'Big Buck Bunny', kind }) as unknown as ItemCard;
    const look = (element: HTMLElement) => [element.className, element.textContent, element.getAttribute('data-tip'), element.querySelector('path')?.getAttribute('d')];
    renderRoutes(services(() => json({}), signedIn), '/item/item-1', () => <CardPlayAction card={card('movie')} />);
    const link = await screen.findByRole('link', { name: 'Play Big Buck Bunny' });
    expect(link.getAttribute('href')).toBe('/play/item-1');
    expect(look(link)).toEqual(['icon-button card-action', '', 'Play Big Buck Bunny', iconPaths.play]);
    cleanup();
    renderRoutes(services(() => json({ itemId: 'e-5' }), signedIn), '/item/item-1', () => <CardPlayAction card={card('show')} />);
    expect(look(await screen.findByRole('button', { name: 'Play Big Buck Bunny' }))).toEqual(['icon-button card-action', '', 'Play Big Buck Bunny', iconPaths.play]);
  });

  it('Seite: Titel, decide mit Profil und UI-Sprache, Direct Play mit Untertitel, beim Verlassen letzter Progress und DELETE', async () => {
    const calls: { method: string; path: string; body: unknown }[] = [];
    const decision = {
      sessionId: 's-1',
      mode: 'directPlay',
      reasons: [],
      streamUrl: 'api/v1/files/f-1?st=tok',
      subtitles: [
        {
          streamId: 't-1',
          language: 'en',
          url: 'api/v1/subtitles/t-1.vtt?st=tok',
          forced: false,
          assUrl: 'api/v1/subtitles/t-1.ass?st=tok',
          infoUrl: 'api/v1/subtitles/t-1/info?st=tok',
        },
      ],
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
    const back = await screen.findByRole('link', { name: 'Back to details' });
    expect(back.getAttribute('href')).toBe('/item/item-1');
    expect([back.className, back.textContent, back.getAttribute('data-tip'), back.getAttribute('data-tip-pos'), back.hasAttribute('title')]).toEqual(['icon-button player-icon player-back', '', 'Back to details', 'below', false]);
    expect(back.querySelector('path')?.getAttribute('d')).toBe(iconPaths.back);
    await screen.findByText('Playback: original file');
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

  it('a decode error in direct play sends one decide with sessionId, position and fallback decodeError', async () => {
    const bodies: Record<string, unknown>[] = [];
    const direct = {
      sessionId: 's-1',
      mode: 'directPlay',
      reasons: [],
      streamUrl: 'api/v1/files/f-1?st=tok',
      subtitles: [],
      startPositionTicks: 0,
      audioTracks: [],
      subtitleTracks: [],
      audioStreamId: null,
      subtitleStreamId: null,
      subtitleBurned: false,
    };
    const fetch = async (request: Request) => {
      const path = new URL(request.url).pathname;
      if (path === '/api/v1/system/info') return json({ stallSeconds: 10 });
      if (path === '/api/v1/playback/decide') {
        bodies.push((await request.json()) as Record<string, unknown>);
        return json(bodies.length === 1 ? direct : { ...direct, mode: 'transcode', streamUrl: 'api/v1/stream/s-1/tok/t1/master.m3u8' });
      }
      if (path.startsWith('/api/v1/sessions/')) return json({ id: 's-1', itemId: 'item-1', mode: 'directPlay', state: 'active' });
      return json(item('movie'));
    };
    const base = services(fetch, signedIn);
    const app = { ...base, baseUrl: 'http://test', session: Object.assign(Object.create(base.session) as AuthSession, { fetch }) };
    renderRoutes(app, '/play/item-1', (id) => <PlayerPage id={id} loadHls={() => Promise.reject(new Error('no hls.js in jsdom'))} />);
    await screen.findByText('Playback: original file');
    const video = document.querySelector('video');
    if (video === null) throw new Error('no video');
    video.currentTime = 42;
    Object.defineProperty(video, 'error', { configurable: true, value: { code: 3 } });
    video.dispatchEvent(new Event('error'));

    await vi.waitFor(() => {
      expect(bodies).toHaveLength(2);
    });
    expect([bodies[1]?.itemId, bodies[1]?.sessionId, bodies[1]?.positionTicks, bodies[1]?.fallback]).toEqual(['item-1', 's-1', 420_000_000, 'decodeError']);
    expect('fallback' in (bodies[0] ?? {})).toBe(false);
  });
});

describe('From start', () => {
  beforeAll(async () => {
    await initI18n(['en']);
  });

  async function firstDecide(fromStart: boolean): Promise<Record<string, unknown>> {
    const bodies: Record<string, unknown>[] = [];
    const started = { ...item('movie'), runtimeSeconds: 1200, userState: { watched: false, positionTicks: 6_000_000_000 } };
    const fetch = async (request: Request) => {
      const path = new URL(request.url).pathname;
      if (path === '/api/v1/system/info') return json({ stallSeconds: 10 });
      if (path === '/api/v1/playback/decide') {
        bodies.push((await request.json()) as Record<string, unknown>);
        return new Response(JSON.stringify({ code: 'playback.limit_reached', status: 429, title: 'x' }), { status: 429, headers: { 'Content-Type': 'application/problem+json' } });
      }
      return json(started);
    };
    const base = services(fetch, signedIn);
    const app = { ...base, baseUrl: 'http://test', session: Object.assign(Object.create(base.session) as AuthSession, { fetch }) };
    renderRoutes(app, '/play/item-1', (id) => <PlayerPage id={id} loadHls={vi.fn()} fromStart={fromStart} />);
    await vi.waitFor(() => {
      expect(bodies).toHaveLength(1);
    });
    cleanup();
    return bodies[0] ?? {};
  }

  it('without start the player decides at the remembered position, with start=0 at 0', async () => {
    expect((await firstDecide(false)).positionTicks).toBe(6_000_000_000);
    expect('positionTicks' in (await firstDecide(true))).toBe(false);
  });
});

describe('Bedienung und Ansichten des Players (Designvorlage „Player“)', () => {
  beforeAll(async () => {
    await initI18n(['en']);
  });

  const baseDecision: Record<string, unknown> = {
    sessionId: 's-1',
    mode: 'directPlay',
    reasons: [],
    streamUrl: 'api/v1/files/f-1?st=tok',
    subtitles: [],
    startPositionTicks: 0,
    audioTracks: [],
    subtitleTracks: [],
    audioStreamId: null,
    subtitleStreamId: null,
    subtitleBurned: false,
  };
  let decision = baseDecision;
  const card = (id: string, n: number, title: string) => ({ id, title, kind: 'episode', indexNumber: n, parentIndexNumber: 1, runtimeSeconds: 1500, poster: null, userState: { watched: n === 3, positionTicks: 0 } });

  function renderPlayer(detail: unknown) {
    const fetch = (request: Request) => {
      const path = new URL(request.url).pathname;
      if (path === '/api/v1/system/info') return json({ stallSeconds: 10 });
      if (path === '/api/v1/playback/decide') return json(decision);
      if (path.startsWith('/api/v1/sessions/')) return json({ id: 's-1', itemId: 'item-1', mode: 'directPlay', state: 'active' });
      if (path === '/api/v1/items/season-1/children') return json([card('e-3', 3, 'Third'), card('e-0', 0, 'Pilot'), card('e-2', 2, 'Second'), card('item-1', 1, 'First')]);
      if (path === '/api/v1/items/season-1') return json({ id: 'season-1', kind: 'season', title: 'Season 1', parentId: 'show-1' });
      if (path === '/api/v1/items/show-1') return json({ id: 'show-1', kind: 'show', title: 'Tides', parentId: null });
      return json(detail);
    };
    const base = services(fetch, signedIn);
    const app = { ...base, baseUrl: 'http://test', session: Object.assign(Object.create(base.session) as AuthSession, { fetch }) };
    return renderRoutes(app, '/play/item-1', (id) => <PlayerPage id={id} loadHls={vi.fn()} />);
  }

  let fullscreenElement: Element | null = null;
  beforeAll(() => {
    Object.defineProperty(document, 'fullscreenElement', { configurable: true, get: () => fullscreenElement });
    Object.defineProperty(document, 'exitFullscreen', {
      configurable: true,
      value: () => {
        fullscreenElement = null;
        document.dispatchEvent(new Event('fullscreenchange'));
        return Promise.resolve();
      },
    });
  });

  function stubRequestFullscreen() {
    const request = vi.fn(() => {
      fullscreenElement = document.querySelector('.player-stage');
      return Promise.resolve();
    });
    Object.defineProperty(HTMLElement.prototype, 'requestFullscreen', { configurable: true, value: request });
    return request;
  }

  it('Browser-Vollbild bis Esc, echtes Vollbild kehrt beim Verlassen in die Ansicht davor zurück', async () => {
    const request = stubRequestFullscreen();
    renderPlayer(item('movie'));
    const stage = await screen.findByRole('region', { name: 'Player: Big Buck Bunny' });
    expect(stage.className).toBe('player-stage player-stage--page');
    const inPage = screen.getByRole('button', { name: 'In page' });
    expect([inPage.className, inPage.textContent, inPage.getAttribute('data-tip'), inPage.getAttribute('aria-pressed'), inPage.hasAttribute('title')]).toEqual(['icon-button player-icon', '', 'In page', 'true', false]);
    expect(inPage.querySelector('path')?.getAttribute('d')).toBe(controlIcons.page);
    expect(screen.getByRole('button', { name: 'Full screen' }).getAttribute('data-tip-align')).toBe('end');

    fireEvent.click(screen.getByRole('button', { name: 'Browser window' }));
    expect(stage.className).toBe('player-stage player-stage--window');
    expect(document.documentElement.classList.contains('player-window-open')).toBe(true);
    expect(screen.getByRole('button', { name: 'Browser window' }).getAttribute('aria-pressed')).toBe('true');
    fireEvent.keyDown(stage, { key: 'Escape' });
    expect(stage.className).toBe('player-stage player-stage--page');
    expect(document.documentElement.classList.contains('player-window-open')).toBe(false);

    fireEvent.click(screen.getByRole('button', { name: 'Browser window' }));
    fireEvent.click(screen.getByRole('button', { name: 'Full screen' }));
    await waitFor(() => {
      expect(stage.className).toBe('player-stage player-stage--fullscreen');
    });
    expect(request.mock.contexts[0]).toBe(stage);
    // Der Browser verlässt das Vollbild selbst (Esc): zurück ins Browser-Vollbild, nicht in die Seite.
    fullscreenElement = null;
    fireEvent(document, new Event('fullscreenchange'));
    expect(stage.className).toBe('player-stage player-stage--window');
  });

  it('leaving fullscreen before React re-rendered still returns to the view before', async () => {
    const request = stubRequestFullscreen();
    renderPlayer(item('movie'));
    const stage = await screen.findByRole('region', { name: 'Player: Big Buck Bunny' });
    fireEvent.click(screen.getByRole('button', { name: 'Browser window' }));

    // Inside one act React renders only at its end: the exit arrives while the last render still shows "window".
    await act(async () => {
      fireEvent.click(screen.getByRole('button', { name: 'Full screen' }));
      await request.mock.results[0]?.value;
      await Promise.resolve();
      fullscreenElement = null;
      document.dispatchEvent(new Event('fullscreenchange'));
    });
    expect(request).toHaveBeenCalledTimes(1);
    expect(stage.className).toBe('player-stage player-stage--window');
  });

  it('Leertaste auf der Bühne spielt ab, auf einem Knopf nicht; Abspielen darf scheitern', async () => {
    const play = vi.spyOn(HTMLMediaElement.prototype, 'play').mockImplementation(() => Promise.reject(new DOMException('blocked', 'NotAllowedError')));
    renderPlayer(item('movie'));
    const stage = await screen.findByRole('region', { name: 'Player: Big Buck Bunny' });
    // Nach dem Laden versucht die Engine selbst zu starten (Autoplay), gezählt wird ab da.
    await screen.findByText('Playback: original file');
    await waitFor(() => {
      expect(play).toHaveBeenCalled();
    });
    const before = play.mock.calls.length;
    fireEvent.keyDown(stage, { key: ' ' });
    expect(play).toHaveBeenCalledTimes(before + 1);
    fireEvent.keyDown(screen.getByRole('button', { name: 'Audio & subtitles' }), { key: ' ' });
    expect(play).toHaveBeenCalledTimes(before + 1);
    expect(screen.getAllByRole('button', { name: 'Play' })).toHaveLength(2);
    play.mockRestore();
  });

  it('episode: title line with the show, the season card in page view, "Up next" plays the next episode', async () => {
    const episode = { ...item('episode'), title: 'First', parentId: 'season-1', indexNumber: 1, parentIndexNumber: 1, summary: 'Mara finds the log.' };
    const router = renderPlayer(episode);
    expect(await screen.findByText('Tides · Season 1 · Episode 1')).toBeDefined();
    const aside = await screen.findByRole('complementary', { name: 'List: Season' });
    await waitFor(() => {
      expect([...aside.querySelectorAll('.player-queue-number')].map((e) => e.textContent)).toEqual(['0', '1', '2', '3']);
    });
    expect(aside.querySelector('[aria-current="true"] .player-queue-title')?.textContent).toBe('1First');
    expect([...aside.querySelectorAll('.player-queue-meta')].map((e) => e.textContent)).toEqual(['25 min', '25 min', '25 min', '25 min · Watched']);
    expect(screen.queryByRole('complementary', { name: 'Up next' })).toBeNull();
    expect(screen.getByText('Mara finds the log.')).toBeDefined();
    fireEvent.click(screen.getByRole('button', { name: 'Up next: Second' }));
    await waitFor(() => {
      expect(router.state.location.pathname).toBe('/play/e-2');
    });
  });

  it('queue button in page view focuses the card and opens no overlay', async () => {
    const scrolled: Element[] = [];
    const scroll = vi.fn(function (this: Element) {
      scrolled.push(this);
    });
    Object.defineProperty(Element.prototype, 'scrollIntoView', { value: scroll, configurable: true, writable: true });
    try {
      const episode = { ...item('episode'), title: 'First', parentId: 'season-1', indexNumber: 1, parentIndexNumber: 1 };
      renderPlayer(episode);
      const stage = await screen.findByRole('region', { name: 'Player: First' });
      const card = await screen.findByRole('complementary', { name: 'List: Season' });
      const button = await screen.findByRole('button', { name: 'Season' });
      expect({ expanded: button.getAttribute('aria-expanded'), controls: button.getAttribute('aria-controls') }).toEqual({ expanded: null, controls: card.id });
      fireEvent.click(button);
      expect(document.activeElement).toBe(card);
      expect(scrolled).toEqual([card]);
      expect(within(stage).queryByRole('region', { name: 'List: Season' })).toBeNull();
      expect(stage.querySelector('.player-queue')).toBeNull();
      expect(within(card).getByRole('heading', { name: 'Season 1' }).tagName).toBe('H3');
    } finally {
      Reflect.deleteProperty(Element.prototype, 'scrollIntoView');
    }
  });

  it('queue button outside page view opens the overlay (title no heading); Esc closes it before the window view; back to page closes it', async () => {
    const episode = { ...item('episode'), title: 'First', parentId: 'season-1', indexNumber: 1, parentIndexNumber: 1 };
    renderPlayer(episode);
    const stage = await screen.findByRole('region', { name: 'Player: First' });
    const button = await screen.findByRole('button', { name: 'Season' });
    fireEvent.click(screen.getByRole('button', { name: 'Browser window' }));
    expect(screen.queryByRole('complementary', { name: 'List: Season' })).toBeNull();
    expect(button.getAttribute('aria-expanded')).toBe('false');
    fireEvent.click(button);
    const overlay = within(stage).getByRole('region', { name: 'List: Season' });
    expect(button.getAttribute('aria-expanded')).toBe('true');
    expect(button.getAttribute('aria-controls')).toBe(overlay.id);
    expect(overlay.querySelector('[aria-current="true"]')?.textContent).toContain('First');
    expect(within(stage).queryAllByRole('heading')).toEqual([]);
    expect(overlay.querySelector('.player-queue-name')?.textContent).toBe('Season 1');

    fireEvent.keyDown(stage, { key: 'Escape' });
    expect(within(stage).queryByRole('region', { name: 'List: Season' })).toBeNull();
    expect(stage.className).toBe('player-stage player-stage--window');
    fireEvent.keyDown(stage, { key: 'Escape' });
    expect(stage.className).toBe('player-stage player-stage--page');
    expect(await screen.findByRole('complementary', { name: 'List: Season' })).toBeDefined();

    fireEvent.click(screen.getByRole('button', { name: 'Browser window' }));
    fireEvent.click(button);
    fireEvent.click(within(stage).getByRole('button', { name: 'Close list' }));
    expect(within(stage).queryByRole('region', { name: 'List: Season' })).toBeNull();

    fireEvent.click(button);
    expect(within(stage).getByRole('region', { name: 'List: Season' })).toBeDefined();
    fireEvent.click(screen.getByRole('button', { name: 'In page' }));
    expect(within(stage).queryByRole('region', { name: 'List: Season' })).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Browser window' }));
    expect(within(stage).queryByRole('region', { name: 'List: Season' })).toBeNull();
    expect(button.getAttribute('aria-expanded')).toBe('false');
  });

  it('while scrubbing the time text and aria-valuetext show the thumb position', async () => {
    renderPlayer({ ...item('movie'), runtimeSeconds: 600 });
    const seek = await screen.findByRole('slider', { name: 'Position' });
    expect(document.querySelector('.player-time')?.textContent).toBe('0:00 / 10:00');
    fireEvent.pointerDown(seek);
    fireEvent.change(seek, { target: { value: '83' } });
    expect(document.querySelector('.player-time')?.textContent).toBe('1:23 / 10:00');
    expect(seek.getAttribute('aria-valuetext')).toBe('1:23 / 10:00');
    fireEvent.pointerUp(window);
  });

  it('subtitles: no default track, above the control bar while it is shown, at the bottom once it fades out', async () => {
    const observed: (() => void)[] = [];
    vi.stubGlobal(
      'ResizeObserver',
      class {
        constructor(private readonly callback: () => void) {}
        observe() {
          observed.push(this.callback);
          this.callback();
        }
        disconnect() {
          return undefined;
        }
      },
    );
    const height = vi.spyOn(HTMLElement.prototype, 'offsetHeight', 'get').mockImplementation(function (this: HTMLElement) {
      return this.classList.contains('player-bottom') ? 96 : 0;
    });
    decision = {
      ...decision,
      subtitles: [
        {
          streamId: 't-1',
          language: 'en',
          url: 'api/v1/subtitles/t-1.vtt?st=tok',
          forced: false,
          assUrl: 'api/v1/subtitles/t-1.ass?st=tok',
          infoUrl: 'api/v1/subtitles/t-1/info?st=tok',
        },
      ],
      subtitleTracks: [{ streamId: 't-1', language: 'en', title: null, codec: 'srt', channels: null, forced: false, default: false, image: false }],
      subtitleStreamId: 't-1',
    };
    try {
      renderPlayer(item('movie'));
      const stage = await screen.findByRole('region', { name: 'Player: Big Buck Bunny' });
      await screen.findByText('Playback: original file');
      const track = await waitFor(() => {
        const found = document.querySelector('track');
        expect(found).not.toBeNull();
        return found as HTMLTrackElement;
      });
      expect(track.hasAttribute('default')).toBe(false);
      const overlay = stage.querySelector<HTMLElement>('.player-subtitles');
      expect(overlay?.className).toBe('player-subtitles is-raised');
      expect(overlay?.style.getPropertyValue('--player-subtitles-offset')).toBe('96px');

      const video = stage.querySelector('video') as HTMLVideoElement;
      Object.defineProperty(video, 'paused', { configurable: true, get: () => false });
      vi.useFakeTimers();
      fireEvent(video, new Event('play'));
      fireEvent.pointerMove(stage);
      act(() => {
        vi.advanceTimersByTime(2999);
      });
      expect(overlay?.className).toBe('player-subtitles is-raised');
      act(() => {
        vi.advanceTimersByTime(1);
      });
      expect(stage.querySelector('.player-overlay')?.className).toBe('player-overlay is-idle');
      expect(overlay?.className).toBe('player-subtitles');
      fireEvent.pointerMove(stage);
      expect(overlay?.className).toBe('player-subtitles is-raised');
    } finally {
      decision = baseDecision;
      height.mockRestore();
      vi.unstubAllGlobals();
    }
  });

  it('Film ohne Playlist: kein Knopf für den nächsten Titel, kein „Up next“', async () => {
    renderPlayer(item('movie'));
    await screen.findByRole('region', { name: 'Player: Big Buck Bunny' });
    await screen.findByText('Playback: original file');
    expect(screen.queryByRole('button', { name: /^Up next/ })).toBeNull();
    expect(screen.queryByRole('button', { name: /^(Season|Playlist)$/ })).toBeNull();
    expect(screen.queryByRole('complementary')).toBeNull();
  });
});

describe('view kept across titles', () => {
  beforeAll(async () => {
    await initI18n(['en']);
  });

  it('a new uncached id in window view keeps the stage, gets its own decide and drops the old tracks', async () => {
    const decided: string[] = [];
    let releaseSecond: () => void = () => undefined;
    const secondLoaded = new Promise<void>((resolve) => {
      releaseSecond = resolve;
    });
    const subtitle = { streamId: 't-1', language: 'en', url: 'api/v1/subtitles/t-1.vtt?st=tok', forced: false, assUrl: 'api/v1/subtitles/t-1.ass?st=tok', infoUrl: 'api/v1/subtitles/t-1/info?st=tok' };
    const decision = (itemId: string) => ({
      sessionId: `s-${itemId}`,
      mode: 'directPlay',
      reasons: [],
      streamUrl: `api/v1/files/${itemId}?st=tok`,
      subtitles: itemId === 'item-1' ? [subtitle] : [],
      startPositionTicks: 0,
      audioTracks: [],
      subtitleTracks: itemId === 'item-1' ? [{ streamId: 't-1', language: 'en', title: null, codec: 'srt', channels: null, forced: false, default: false, image: false }] : [],
      audioStreamId: null,
      subtitleStreamId: itemId === 'item-1' ? 't-1' : null,
      subtitleBurned: false,
    });
    const fetch = async (request: Request) => {
      const path = new URL(request.url).pathname;
      if (path === '/api/v1/system/info') return json({ stallSeconds: 10 });
      if (path === '/api/v1/playback/decide') {
        const itemId = ((await request.json()) as { itemId: string }).itemId;
        decided.push(itemId);
        return json(decision(itemId));
      }
      if (path.startsWith('/api/v1/sessions/')) return json({ id: 's-1', itemId: 'item-1', mode: 'directPlay', state: 'active' });
      if (path === '/api/v1/items/item-2') {
        await secondLoaded;
        return json({ id: 'item-2', title: 'Sintel', kind: 'movie' });
      }
      return json(item('movie'));
    };
    const base = services(fetch, signedIn);
    const app = { ...base, baseUrl: 'http://test', session: Object.assign(Object.create(base.session) as AuthSession, { fetch }) };
    const loadHls = vi.fn();
    const root = createRootRoute({ component: () => <Outlet /> });
    const play = createRoute({
      getParentRoute: () => root,
      path: '/play/$id',
      component: function Play() {
        const { id } = play.useParams();
        return <PlayerPage id={id} loadHls={loadHls} />;
      },
    });
    const router = createRouter({ routeTree: root.addChildren([play]), history: createMemoryHistory({ initialEntries: ['/play/item-1'] }) });
    render(
      <ServicesProvider services={app}>
        <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
          <RouterProvider router={router} />
        </QueryClientProvider>
      </ServicesProvider>,
    );

    const stage = await screen.findByRole('region', { name: 'Player: Big Buck Bunny' });
    await waitFor(() => {
      expect(document.querySelector('track')?.getAttribute('src')).toBe('http://test/api/v1/subtitles/t-1.vtt?st=tok');
    });
    fireEvent.click(screen.getByRole('button', { name: 'Browser window' }));
    expect(document.documentElement.classList.contains('player-window-open')).toBe(true);

    await act(async () => {
      await router.navigate({ to: '/play/$id', params: { id: 'item-2' } });
    });
    expect(document.querySelector('.player-stage')).toBe(stage);
    expect(stage.className).toBe('player-stage player-stage--window');
    expect(document.documentElement.classList.contains('player-window-open')).toBe(true);

    releaseSecond();
    expect(await screen.findByRole('region', { name: 'Player: Sintel' })).toBe(stage);
    await waitFor(() => {
      expect(decided).toEqual(['item-1', 'item-2']);
    });
    await waitFor(() => {
      expect(document.querySelector('video')?.getAttribute('src')).toBe('http://test/api/v1/files/item-2?st=tok');
    });
    expect(document.querySelector('track')).toBeNull();
    expect(stage.className).toBe('player-stage player-stage--window');
    expect(document.documentElement.classList.contains('player-window-open')).toBe(true);
  });
});

describe('Regal-Knöpfe und Qualität im Player (Designvorlage „Player“)', () => {
  beforeAll(async () => {
    await initI18n(['en']);
  });

  const decision = (streamUrl: string, mode: string) => ({
    sessionId: 's-1',
    mode,
    reasons: [],
    streamUrl,
    subtitles: [],
    startPositionTicks: 0,
    audioTracks: [],
    subtitleTracks: [],
    audioStreamId: null,
    subtitleStreamId: null,
    subtitleBurned: false,
  });

  function ShelfAction({ title }: ItemSlotProps) {
    return <button type="button">{`Shelve ${title.name ?? ''}`}</button>;
  }

  function renderWith(maxQuality: string | null, decide: (body: Record<string, unknown>) => Promise<Response>) {
    const fetch = async (request: Request) => {
      const path = new URL(request.url).pathname;
      if (path === '/api/v1/system/info') return json({ stallSeconds: 10 });
      if (path === '/api/v1/users/me') return json({ id: 'u-1', playbackPrefs: maxQuality === null ? null : { maxQuality } });
      if (path === '/api/v1/playback/decide') return decide((await request.json()) as Record<string, unknown>);
      if (path.startsWith('/api/v1/sessions/')) return json({ id: 's-1', itemId: 'item-1', mode: 'directPlay', state: 'active' });
      return json(item('movie'));
    };
    const base = services(fetch, signedIn);
    const app = { ...base, baseUrl: 'http://test', session: Object.assign(Object.create(base.session) as AuthSession, { fetch }) };
    const slots = collectSlots([{ actions: [{ order: 5, Component: PlayAction }] }, { actions: [{ order: 10, Component: ShelfAction }] }]);
    renderRoutes(app, '/play/item-1', (id) => (
      <ItemSlotsContext.Provider value={slots}>
        <PlayerPage id={id} loadHls={vi.fn()} />
      </ItemSlotsContext.Provider>
    ));
  }

  it('unter dem Player stehen die Knöpfe des Slots actions, aber kein Abspielknopf', async () => {
    renderWith(null, () => json(decision('api/v1/files/f-1?st=a', 'directPlay')));
    expect(await screen.findByRole('button', { name: 'Shelve Big Buck Bunny' })).toBeDefined();
    expect(screen.queryByRole('link', { name: 'Play' })).toBeNull();
  });

  it('Qualität: Stufen ab der Grenze der Einstellungen, Wechsel per decide mit sessionId, Position und maxResolution', async () => {
    const bodies: Record<string, unknown>[] = [];
    renderWith('1080p', (body) => {
      bodies.push(body);
      return json(decision(`api/v1/files/f-1?st=${String(bodies.length)}`, 'directPlay'));
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Quality: 1080p' }));
    const select = screen.getByRole('combobox', { name: 'Quality' });
    expect([...select.querySelectorAll('option')].map((o) => o.textContent)).toEqual(['1080p', '720p', '480p']);
    expect((bodies[0]?.deviceProfile as Record<string, unknown>).maxResolution).toBeUndefined();

    fireEvent.change(select, { target: { value: '720p' } });
    expect(await screen.findByRole('button', { name: 'Quality: 720p' })).toBeDefined();
    expect(bodies).toHaveLength(2);
    expect(bodies[1]?.sessionId).toBe('s-1');
    expect(bodies[1]?.positionTicks).toBe(0);
    expect((bodies[1]?.deviceProfile as Record<string, unknown>).maxResolution).toBe('720p');
    expect(document.querySelector('video')?.getAttribute('src')).toBe('http://test/api/v1/files/f-1?st=2');
  });

  it('Qualität: abgelehnter Wechsel zeigt den Fehler, die Stufe bleibt', async () => {
    let calls = 0;
    renderWith(null, () => {
      calls += 1;
      if (calls === 1) return json(decision('api/v1/files/f-1?st=a', 'directPlay'));
      return Promise.resolve(new Response(JSON.stringify({ code: 'playback.limit_reached', status: 429, title: 'x' }), { status: 429, headers: { 'Content-Type': 'application/problem+json' } }));
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Quality: Original' }));
    const select = screen.getByRole('combobox', { name: 'Quality' });
    expect([...select.querySelectorAll('option')].map((o) => o.textContent)).toEqual(['Original', '4K (2160p)', '1080p', '720p', '480p']);
    fireEvent.change(select, { target: { value: '480p' } });
    expect((await screen.findByRole('alert')).textContent).toContain('playback limit');
    expect(screen.getByRole('button', { name: 'Quality: Original' })).toBeDefined();
    expect(screen.getByText('Playback: original file')).toBeDefined();
  });
});

describe('Zeit der Bedienung', () => {
  it('Sprung bleibt in [0, Dauer], ohne Dauer nur nach unten begrenzt', () => {
    expect(clampSeek(5, -10, 100)).toBe(0);
    expect(clampSeek(95, 10, 100)).toBe(100);
    expect(clampSeek(40, 10, 100)).toBe(50);
    expect(clampSeek(95, 10, 0)).toBe(105);
  });

  it('Uhr als m:ss bzw. h:mm:ss, negativ und Bruchteile abgeschnitten', () => {
    expect(formatClock(-3)).toBe('0:00');
    expect(formatClock(59.9)).toBe('0:59');
    expect(formatClock(3599)).toBe('59:59');
    expect(formatClock(3600)).toBe('1:00:00');
  });
});
