import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider, type AnyRouter } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import i18n from 'i18next';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import type { YouTubeAccountView, YouTubeLibraryView, YouTubeSubscriptionView, YouTubeVideoView } from './api';
import { parseYouTubeAccountSearch, parseYouTubeWatchSearch } from './search';
import { YouTubeAccountPage } from './YouTubeAccountPage';
import { YouTubeLibraryPage } from './YouTubeLibraryPage';
import { YouTubeChannelPage, YouTubePlaylistPage } from './YouTubeListPages';
import { YouTubeWatchPage } from './YouTubeWatchPage';

interface Call {
  readonly method: string;
  readonly path: string;
  readonly query: string;
  readonly body: unknown;
}

type Handler = (call: Call) => Response | undefined;

const json = (body: unknown, status = 200) =>
  new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const problem = (code: string, status: number) =>
  new Response(JSON.stringify({ status, code, title: code }), { status, headers: { 'Content-Type': 'application/problem+json' } });

const lib = 'lib-1';
const base = `/api/v1/youtube/libraries/${lib}`;
const channelA = 'UCaaaaaaaaaaaaaaaaaaaaaa';
const channelB = 'UCbbbbbbbbbbbbbbbbbbbbbb';
const user: AuthState = { status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd1' };

const library = (over: Partial<YouTubeLibraryView> = {}): YouTubeLibraryView => ({
  libraryId: lib,
  name: 'Kanäle',
  linkAvailable: true,
  state: 'active',
  reason: null,
  channelTitle: 'Mein Kanal',
  ...over,
});

const account = (over: Partial<YouTubeAccountView> = {}): YouTubeAccountView => ({
  linkAvailable: true,
  state: 'none',
  reason: null,
  channelTitle: null,
  linkedAt: null,
  ...over,
});

const subscription = (channelId: string, title: string, bell = true): YouTubeSubscriptionView => ({
  channelId,
  title,
  thumbUrl: `https://yt3.ggpht.com/${channelId}=s800`,
  bell,
});

const video = (videoId: string, over: Partial<YouTubeVideoView> = {}): YouTubeVideoView => ({
  videoId,
  title: `Video ${videoId}`,
  channelId: channelA,
  channelTitle: 'Werkstatt',
  publishedAt: '2026-12-10T12:00:00Z',
  thumbUrl: `https://i.ytimg.com/vi/${videoId}/hqdefault.jpg`,
  watched: false,
  positionSeconds: null,
  ...over,
});

function fakeApi(handler: Handler) {
  const calls: Call[] = [];
  const fetch = async (request: Request) => {
    const url = new URL(request.url);
    const text = request.method === 'GET' ? '' : await request.text();
    const call: Call = { method: request.method, path: url.pathname, query: url.search, body: text === '' ? undefined : JSON.parse(text) };
    calls.push(call);
    return handler(call) ?? problem('request.not_implemented', 501);
  };
  return { calls, fetch };
}

function renderAt(path: string, handler: Handler) {
  const api = fakeApi(handler);
  const session = { subscribe: () => () => undefined, getState: () => user } as unknown as AuthSession;
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  const services: AppServices = { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch: api.fetch }), events };
  const root = createRootRoute({ component: Outlet, notFoundComponent: () => null });
  const libraryRoute = createRoute({
    getParentRoute: () => root,
    path: '/youtube/$libraryId',
    component: function Page() {
      return <YouTubeLibraryPage libraryId={libraryRoute.useParams().libraryId} />;
    },
  });
  const channelRoute = createRoute({
    getParentRoute: () => root,
    path: '/youtube/$libraryId/channel/$channelId',
    component: function Page() {
      const { libraryId, channelId } = channelRoute.useParams();
      return <YouTubeChannelPage libraryId={libraryId} channelId={channelId} />;
    },
  });
  const playlistRoute = createRoute({
    getParentRoute: () => root,
    path: '/youtube/$libraryId/playlist/$playlistId',
    component: function Page() {
      const { libraryId, playlistId } = playlistRoute.useParams();
      return <YouTubePlaylistPage libraryId={libraryId} playlistId={playlistId} />;
    },
  });
  const watchRoute = createRoute({
    getParentRoute: () => root,
    path: '/youtube/$libraryId/watch/$videoId',
    validateSearch: parseYouTubeWatchSearch,
    component: function Page() {
      const { libraryId, videoId } = watchRoute.useParams();
      return <YouTubeWatchPage key={videoId} libraryId={libraryId} videoId={videoId} search={watchRoute.useSearch()} />;
    },
  });
  const accountRoute = createRoute({
    getParentRoute: () => root,
    path: '/account/youtube',
    validateSearch: parseYouTubeAccountSearch,
    component: function Page() {
      return <YouTubeAccountPage search={accountRoute.useSearch()} />;
    },
  });
  const router: AnyRouter = createRouter({
    routeTree: root.addChildren([libraryRoute, channelRoute, playlistRoute, watchRoute, accountRoute]),
    history: createMemoryHistory({ initialEntries: [path] }),
  });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={client}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return { ...api, router };
}

const writes = (calls: readonly Call[]) => calls.filter((c) => c.method !== 'GET').map(({ method, path, body }) => ({ method, path, body }));

const iconOf = (button: HTMLElement) => button.querySelector('path')?.getAttribute('d');

function withLocation<T>(run: (assigned: string[]) => Promise<T>): Promise<T> {
  const assigned: string[] = [];
  const original = window.location;
  Object.defineProperty(window, 'location', {
    configurable: true,
    value: { origin: original.origin, href: original.href, pathname: original.pathname, search: original.search, hash: original.hash, assign: (url: string) => assigned.push(url) },
  });
  return run(assigned).finally(() => {
    Object.defineProperty(window, 'location', { configurable: true, value: original });
  });
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
  vi.useRealTimers();
});

describe('library page', () => {
  it('without a link sends the user to the account page and reads nothing from YouTube', async () => {
    const { calls } = renderAt(`/youtube/${lib}`, (call) => (call.path === base ? json(library({ state: 'none', channelTitle: null })) : undefined));

    const prompt = await screen.findByRole('region', { name: 'Link YouTube account' });
    expect(within(prompt).getByRole('link', { name: 'Link YouTube account' }).getAttribute('href')).toBe('/account/youtube');
    expect(calls.map((c) => c.path)).toEqual([base]);
  });

  it('asks for the relink after a broken link and names the admin when no client is set', async () => {
    renderAt(`/youtube/${lib}`, (call) => (call.path === base ? json(library({ state: 'needs-relink', reason: 'youtube.grant_revoked' })) : undefined));
    const relink = await screen.findByRole('region', { name: 'Link YouTube account again' });
    expect(within(relink).getByRole('link', { name: 'Link again' }).getAttribute('href')).toBe('/account/youtube');
    cleanup();

    renderAt(`/youtube/${lib}`, (call) => (call.path === base ? json(library({ linkAvailable: false, state: 'none' })) : undefined));
    const hint = await screen.findByRole('region', { name: 'YouTube is not set up yet' });
    expect(within(hint).queryByRole('link')).toBeNull();
  });

  it('lists subscriptions with their bell, switches it and opens channel, video and playlist from their list', async () => {
    let bells: Record<string, boolean> = { [channelA]: true, [channelB]: false };
    const { calls } = renderAt(`/youtube/${lib}`, (call) => {
      if (call.path === base) return json(library());
      if (call.path === `${base}/channels`)
        return json({ items: [subscription(channelA, 'Werkstatt', bells[channelA]), subscription(channelB, 'Garten', bells[channelB])], truncated: false });
      if (call.path === `${base}/channels/${channelA}/bell`) {
        bells = { ...bells, [channelA]: (call.body as { on: boolean }).on };
        return json(subscription(channelA, 'Werkstatt', bells[channelA]));
      }
      if (call.path === `${base}/videos`) return json({ items: [video('AAAAAAAAAA1')], nextBefore: null, partial: false });
      if (call.path === `${base}/playlists`)
        return json({ items: [{ playlistId: 'PLmine', title: 'Später', thumbUrl: null, itemCount: 4 }], truncated: false });
      return undefined;
    });

    const werkstatt = await screen.findByRole('button', { name: 'Bell for Werkstatt' });
    const garten = screen.getByRole('button', { name: 'Bell for Garten' });
    expect([werkstatt.getAttribute('aria-pressed'), iconOf(werkstatt), garten.getAttribute('aria-pressed'), iconOf(garten)]).toEqual([
      'true', iconPaths.bellRing, 'false', iconPaths.bellOff,
    ]);
    fireEvent.click(werkstatt);
    await waitFor(() => { expect(screen.getByRole('button', { name: 'Bell for Werkstatt' }).getAttribute('aria-pressed')).toBe('false'); });
    expect(iconOf(screen.getByRole('button', { name: 'Bell for Werkstatt' }))).toBe(iconPaths.bellOff);
    expect(writes(calls)).toEqual([{ method: 'PUT', path: `${base}/channels/${channelA}/bell`, body: { on: false } }]);

    expect(screen.getByRole('link', { name: 'Werkstatt' }).getAttribute('href')).toBe(`/youtube/${lib}/channel/${channelA}`);
    expect((await screen.findByRole('link', { name: 'Video AAAAAAAAAA1' })).getAttribute('href')).toBe(`/youtube/${lib}/watch/AAAAAAAAAA1?from=feed`);
    expect((await screen.findByRole('link', { name: 'Später' })).getAttribute('href')).toBe(`/youtube/${lib}/playlist/PLmine`);
    expect(screen.getByText('4 videos')).toBeDefined();
  });

  it('loads older videos from the cursor, says when not every feed was read and shows the quota error', async () => {
    const { calls } = renderAt(`/youtube/${lib}`, (call) => {
      if (call.path === base) return json(library());
      if (call.path === `${base}/channels`) return json({ items: [], truncated: false });
      if (call.path === `${base}/playlists`) return problem('youtube.quota_exceeded', 409);
      if (call.path === `${base}/videos` && call.query === '?limit=30') return json({ items: [video('AAAAAAAAAA2')], nextBefore: 'cur-1', partial: true });
      if (call.path === `${base}/videos` && call.query === '?limit=30&before=cur-1') return json({ items: [video('AAAAAAAAAA1')], nextBefore: null, partial: false });
      return undefined;
    });

    expect(await screen.findByText('Not all subscriptions have been read yet. Reload the page in a moment.')).toBeDefined();
    expect(await screen.findByText("This server's daily YouTube quota is used up. It resets at midnight Pacific Time.")).toBeDefined();
    expect(screen.getByText('Your YouTube account has no subscriptions.')).toBeDefined();
    fireEvent.click(await screen.findByRole('button', { name: 'Load more' }));
    expect(await screen.findByRole('link', { name: 'Video AAAAAAAAAA1' })).toBeDefined();
    expect(screen.queryByRole('button', { name: 'Load more' })).toBeNull();
    expect(calls.filter((c) => c.path === `${base}/videos`).map((c) => c.query)).toEqual(['?limit=30', '?limit=30&before=cur-1']);
  });

  it('marks a video watched and shows the answer in the list', async () => {
    const { calls } = renderAt(`/youtube/${lib}`, (call) => {
      if (call.path === base) return json(library());
      if (call.path === `${base}/channels`) return json({ items: [], truncated: false });
      if (call.path === `${base}/playlists`) return json({ items: [], truncated: false });
      if (call.path === `${base}/videos`) return json({ items: [video('AAAAAAAAAA1')], nextBefore: null, partial: false });
      if (call.path === `${base}/videos/AAAAAAAAAA1/state`) return json({ videoId: 'AAAAAAAAAA1', watched: true, positionSeconds: null });
      return undefined;
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Mark Video AAAAAAAAAA1 as watched' }));
    expect(await screen.findByRole('button', { name: 'Watched: Video AAAAAAAAAA1 – mark as unwatched' })).toBeDefined();
    expect(writes(calls)).toEqual([{ method: 'PUT', path: `${base}/videos/AAAAAAAAAA1/state`, body: { watched: true } }]);
  });
});

describe('channel and playlist pages', () => {
  it('lists a channel\'s uploads page by page with its bell and opens videos from the channel', async () => {
    const { calls } = renderAt(`/youtube/${lib}/channel/${channelA}`, (call) => {
      if (call.path === base) return json(library());
      if (call.path === `${base}/channels/${channelA}/videos` && call.query === '')
        return json({ channelId: channelA, title: 'Werkstatt', thumbUrl: null, bell: false, items: [video('AAAAAAAAAA3')], nextPage: 'p2' });
      if (call.path === `${base}/channels/${channelA}/videos` && call.query === '?page=p2')
        return json({ channelId: channelA, title: 'Werkstatt', thumbUrl: null, bell: false, items: [video('AAAAAAAAAA1')], nextPage: null });
      return undefined;
    });

    expect(await screen.findByRole('heading', { name: 'Werkstatt' })).toBeDefined();
    expect(screen.getByRole('button', { name: 'Bell for Werkstatt' }).getAttribute('aria-pressed')).toBe('false');
    expect(screen.getByRole('link', { name: 'Video AAAAAAAAAA3' }).getAttribute('href')).toBe(`/youtube/${lib}/watch/AAAAAAAAAA3?from=channel%3A${channelA}`);
    fireEvent.click(screen.getByRole('button', { name: 'Load more' }));
    expect(await screen.findByRole('link', { name: 'Video AAAAAAAAAA1' })).toBeDefined();
    expect(calls.filter((c) => c.path.endsWith('/videos')).map((c) => c.query)).toEqual(['', '?page=p2']);
  });

  it('lists a playlist in its order and opens each entry with its position', async () => {
    renderAt(`/youtube/${lib}/playlist/PLmine`, (call) => {
      if (call.path === base) return json(library());
      if (call.path === `${base}/playlists/PLmine`)
        return json({ playlistId: 'PLmine', title: 'Später', truncated: false, items: [video('AAAAAAAAAA2', { position: 0 }), video('AAAAAAAAAA1', { position: 1 })] });
      return undefined;
    });

    const list = await screen.findByRole('list', { name: 'Später' });
    expect(within(list).getAllByRole('link').map((l) => l.getAttribute('href'))).toEqual([
      `/youtube/${lib}/watch/AAAAAAAAAA2?from=playlist%3APLmine&position=0`,
      `/youtube/${lib}/watch/AAAAAAAAAA1?from=playlist%3APLmine&position=1`,
    ]);
  });
});

describe('account page', () => {
  it('links through the URL the server built and shows the error of a failed consent', async () => {
    await withLocation(async (assigned) => {
      const { calls } = renderAt('/account/youtube?linkError=youtube.oauth_denied', (call) => {
        if (call.path === '/api/v1/youtube/account') return json(account());
        if (call.path === '/api/v1/youtube/account/link') return json({ url: 'https://accounts.google.com/o/oauth2/v2/auth?state=s' });
        return undefined;
      });
      expect(await screen.findByText('The Google sign-in was cancelled. Your account is not linked.')).toBeDefined();
      expect(await screen.findByText('No YouTube account linked.')).toBeDefined();
      expect(screen.queryByRole('link', { name: 'Manage access in your Google account' })).toBeNull();
      fireEvent.click(screen.getByRole('button', { name: 'Link YouTube account' }));
      await waitFor(() => { expect(assigned).toEqual(['https://accounts.google.com/o/oauth2/v2/auth?state=s']); });
      expect(writes(calls)).toEqual([{ method: 'POST', path: '/api/v1/youtube/account/link', body: undefined }]);
    });
  });

  it('shows a broken link with its reason, offers relink and unlinks after confirming', async () => {
    let current = account({ state: 'needs-relink', reason: 'youtube.client_changed', channelTitle: 'Mein Kanal', linkedAt: '2026-12-01T00:00:00Z' });
    const { calls } = renderAt('/account/youtube', (call) => {
      if (call.path === '/api/v1/youtube/account' && call.method === 'GET') return json(current);
      if (call.path === '/api/v1/youtube/account' && call.method === 'DELETE') {
        current = account();
        return new Response(null, { status: 204 });
      }
      return undefined;
    });

    expect(await screen.findByText('The link has to be renewed.')).toBeDefined();
    expect(screen.getByText('An admin changed the Google OAuth client.')).toBeDefined();
    expect(screen.getByRole('button', { name: 'Link again' })).toBeDefined();
    expect(screen.getByRole('link', { name: 'Manage access in your Google account' }).getAttribute('href')).toBe('https://myaccount.google.com/permissions');
    fireEvent.click(screen.getByRole('button', { name: 'Unlink' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Unlink' }));
    expect(await screen.findByText('No YouTube account linked.')).toBeDefined();
    expect(writes(calls)).toEqual([{ method: 'DELETE', path: '/api/v1/youtube/account', body: undefined }]);
  });

  it('without an OAuth client offers no link and shows an active link with its channel', async () => {
    renderAt('/account/youtube', (call) => (call.path === '/api/v1/youtube/account' ? json(account({ linkAvailable: false })) : undefined));
    expect(await screen.findByText('An admin has to add a Google OAuth client under Integrations.')).toBeDefined();
    expect(screen.queryByRole('button', { name: 'Link YouTube account' })).toBeNull();
    cleanup();

    renderAt('/account/youtube', (call) => (call.path === '/api/v1/youtube/account' ? json(account({ state: 'active', channelTitle: 'Mein Kanal' })) : undefined));
    expect(await screen.findByText('Linked to Mein Kanal.')).toBeDefined();
    expect(screen.queryByRole('button', { name: 'Link YouTube account' })).toBeNull();
  });

  it.each([
    ['en', 'YouTube account', 'YouTube is disabled on this server. An admin can enable it under Addons.'],
    ['de', 'YouTube-Konto', 'YouTube ist auf diesem Server deaktiviert. Ein Admin kann es unter Addons aktivieren.'],
  ])('says in %s that YouTube is switched off, without an error, also after the callback of a server without it', async (language, title, text) => {
    await i18n.changeLanguage(language);
    try {
      renderAt('/account/youtube?linkError=youtube.oauth_failed', (call) => (call.path === '/api/v1/youtube/account' ? problem('addon.not_found', 404) : undefined));

      expect(await screen.findByText(text)).toBeDefined();
      expect(screen.getByRole('heading', { name: title })).toBeDefined();
      expect([screen.queryByRole('alert'), screen.queryByRole('button')]).toEqual([null, null]);
    } finally {
      cleanup();
      await i18n.changeLanguage('en');
    }
  });

  it('says that YouTube is switched off when starting the link finds it gone', async () => {
    renderAt('/account/youtube', (call) => {
      if (call.path === '/api/v1/youtube/account') return json(account());
      if (call.path === '/api/v1/youtube/account/link') return problem('addon.not_found', 404);
      return undefined;
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Link YouTube account' }));

    expect(await screen.findByText('YouTube is disabled on this server. An admin can enable it under Addons.')).toBeDefined();
    expect([screen.queryByRole('alert'), screen.queryByRole('button')]).toEqual([null, null]);
  });

  it('shows any other error as before, next to the error of the consent', async () => {
    renderAt('/account/youtube?linkError=youtube.oauth_failed', (call) => (call.path === '/api/v1/youtube/account' ? problem('youtube.busy', 409) : undefined));

    await waitFor(() => {
      expect(screen.getAllByRole('alert').map((a) => a.textContent)).toEqual([
        'Google did not grant access. Link your account again.',
        'Your YouTube link is being changed right now. Try again in a moment.',
      ]);
    });
  });
});

describe('watch page', () => {
  const origin = 'https://www.youtube-nocookie.com';

  function post(frame: HTMLIFrameElement, data: unknown, from = origin) {
    act(() => {
      window.dispatchEvent(new MessageEvent('message', { data: JSON.stringify(data), origin: from, source: frame.contentWindow }));
    });
  }

  function watchHandler(current: YouTubeVideoView) {
    return (call: Call) => {
      if (call.path === base) return json(library());
      if (call.path === `${base}/videos/${current.videoId}` && call.method === 'GET') return json(current);
      if (call.path === `${base}/videos/${current.videoId}/state`) {
        const body = call.body as { watched?: boolean; positionSeconds?: number };
        return json({ videoId: current.videoId, watched: body.watched ?? current.watched, positionSeconds: body.positionSeconds ?? current.positionSeconds });
      }
      return undefined;
    };
  }

  it('embeds youtube-nocookie with the js api, resume start, no picture-in-picture and the strict referrer', async () => {
    renderAt(`/youtube/${lib}/watch/AAAAAAAAAA1`, watchHandler(video('AAAAAAAAAA1', { positionSeconds: 42 })));
    const frame = await screen.findByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA1');
    const src = new URL(frame.src);
    expect([src.origin, src.pathname, src.searchParams.get('enablejsapi'), src.searchParams.get('origin'), src.searchParams.get('start')]).toEqual([
      origin,
      '/embed/AAAAAAAAAA1',
      '1',
      window.location.origin,
      '42',
    ]);
    expect(frame.getAttribute('referrerpolicy')).toBe('strict-origin-when-cross-origin');
    expect(frame.getAttribute('allow')).toContain("picture-in-picture 'none'");
    expect(screen.getByRole('link', { name: 'Back to Kanäle' }).getAttribute('href')).toBe(`/youtube/${lib}`);
  });

  it('stores the position every 15 s, marks watched at 90 % once and ignores other origins', async () => {
    const { calls } = renderAt(`/youtube/${lib}/watch/AAAAAAAAAA1`, watchHandler(video('AAAAAAAAAA1')));
    const frame = await screen.findByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA1');

    post(frame, { event: 'infoDelivery', info: { currentTime: 95, duration: 100 } }, 'https://evil.example');
    post(frame, { event: 'infoDelivery', info: { currentTime: 10, duration: 100, playerState: 1 } });
    post(frame, { event: 'infoDelivery', info: { currentTime: 16.4 } });
    post(frame, { event: 'infoDelivery', info: { currentTime: 20 } });
    post(frame, { event: 'infoDelivery', info: { currentTime: 91, duration: 100 } });
    post(frame, { event: 'infoDelivery', info: { currentTime: 99, duration: 100 } });
    post(frame, { event: 'onStateChange', info: 0 });

    await waitFor(() => {
      expect(writes(calls)).toEqual([
        { method: 'PUT', path: `${base}/videos/AAAAAAAAAA1/state`, body: { positionSeconds: 16 } },
        { method: 'PUT', path: `${base}/videos/AAAAAAAAAA1/state`, body: { positionSeconds: 91, watched: true } },
      ]);
    });
    expect(await screen.findByRole('button', { name: 'Watched: Video AAAAAAAAAA1 – mark as unwatched' })).toBeDefined();
  });

  it('stores the last position when the page goes away', async () => {
    const { calls, router } = renderAt(`/youtube/${lib}/watch/AAAAAAAAAA1`, (call) =>
      call.path === base ? json(library({ state: 'none' })) : watchHandler(video('AAAAAAAAAA1'))(call),
    );
    const frame = await screen.findByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA1');
    post(frame, { event: 'infoDelivery', info: { currentTime: 7.8, duration: 100 } });
    await act(async () => {
      await router.navigate({ to: '/youtube/$libraryId', params: { libraryId: lib } });
    });

    await waitFor(() => { expect(writes(calls)).toEqual([{ method: 'PUT', path: `${base}/videos/AAAAAAAAAA1/state`, body: { positionSeconds: 7 } }]); });
    expect(screen.queryByTitle('YouTube player: Video AAAAAAAAAA1')).toBeNull();
  });

  it('shows a removed video without storing anything and links a refused embed to YouTube', async () => {
    const first = renderAt(`/youtube/${lib}/watch/AAAAAAAAAA1`, watchHandler(video('AAAAAAAAAA1')));
    post(await screen.findByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA1'), { event: 'onError', info: 100 });
    expect((await screen.findByRole('alert')).textContent).toBe('This video was removed or made private.');
    expect(writes(first.calls)).toEqual([]);
    cleanup();

    renderAt(`/youtube/${lib}/watch/AAAAAAAAAA2`, watchHandler(video('AAAAAAAAAA2')));
    post(await screen.findByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA2'), { event: 'onError', info: 150 });
    const alert = await screen.findByRole('alert');
    expect(within(alert).getByRole('link', { name: 'Open on YouTube' }).getAttribute('href')).toBe('https://www.youtube.com/watch?v=AAAAAAAAAA2');
  });

  function listHandler(videos: readonly YouTubeVideoView[], next: Record<string, YouTubeVideoView | null>) {
    return (call: Call) => {
      if (call.path === base) return json(library());
      const match = /\/videos\/([^/]+)(\/next|\/state)?$/u.exec(call.path);
      const current = videos.find((v) => v.videoId === match?.[1]);
      if (current === undefined) return undefined;
      if (match?.[2] === '/next') {
        const target = next[current.videoId];
        return target === null || target === undefined ? new Response(null, { status: 204 }) : json(target);
      }
      if (match?.[2] === '/state') return json({ videoId: current.videoId, watched: true, positionSeconds: null });
      return json(current);
    };
  }

  it('after the end counts down five seconds and replaces the page with the next video of the list, autoplaying', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const videos = [video('AAAAAAAAAA1', { position: 0 }), video('AAAAAAAAAA2', { position: 1 })];
    const { calls, router } = renderAt(`/youtube/${lib}/watch/AAAAAAAAAA1?from=playlist%3APLmine&position=0`, listHandler(videos, { AAAAAAAAAA1: videos[1] ?? null }));
    const frame = await screen.findByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA1');
    expect(new URL(frame.src).searchParams.has('autoplay')).toBe(false);

    post(frame, { event: 'onStateChange', info: 0 });
    const overlay = await screen.findByRole('region', { name: 'Up next: Video AAAAAAAAAA2' });
    expect(within(overlay).getByRole('status').textContent).toBe('Starts in 5 seconds.');
    expect(document.querySelector('.youtube-frame iframe')).not.toBeNull();
    expect(overlay.closest('.youtube-frame')).toBeNull();
    await act(async () => { await vi.advanceTimersByTimeAsync(4000); });
    expect(within(overlay).getByRole('status').textContent).toBe('Starts in 1 second.');
    await act(async () => { await vi.advanceTimersByTimeAsync(1000); });

    const nextFrame = await screen.findByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA2');
    expect(new URL(nextFrame.src).searchParams.get('autoplay')).toBe('1');
    expect(router.state.location.href).toBe(`/youtube/${lib}/watch/AAAAAAAAAA2?from=playlist%3APLmine&position=1&autoplay=1`);
    expect((router.history as { readonly length: number }).length).toBe(1);
    expect(calls.filter((c) => c.path.endsWith('/next')).map((c) => c.query)).toEqual(['?from=playlist%3APLmine&position=0']);
  });

  it('starts the next video at once with Now, stays with Cancel and shows nothing at the end of the list', async () => {
    const videos = [video('AAAAAAAAAA1'), video('AAAAAAAAAA2'), video('AAAAAAAAAA3')];
    const now = renderAt(`/youtube/${lib}/watch/AAAAAAAAAA1?from=feed`, listHandler(videos, { AAAAAAAAAA1: videos[1] ?? null }));
    post(await screen.findByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA1'), { event: 'onStateChange', info: 0 });
    fireEvent.click(await screen.findByRole('button', { name: 'Now' }));
    expect(await screen.findByTitle('YouTube player: Video AAAAAAAAAA2')).toBeDefined();
    expect(now.router.state.location.href).toBe(`/youtube/${lib}/watch/AAAAAAAAAA2?from=feed&autoplay=1`);
    cleanup();

    vi.useFakeTimers({ shouldAdvanceTime: true });
    renderAt(`/youtube/${lib}/watch/AAAAAAAAAA1?from=feed`, listHandler(videos, { AAAAAAAAAA1: videos[1] ?? null }));
    post(await screen.findByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA1'), { event: 'onStateChange', info: 0 });
    fireEvent.click(await screen.findByRole('button', { name: 'Cancel' }));
    await act(async () => { await vi.advanceTimersByTimeAsync(6000); });
    expect(screen.queryByRole('region', { name: /Up next/u })).toBeNull();
    expect(screen.getByTitle('YouTube player: Video AAAAAAAAAA1')).toBeDefined();
    cleanup();
    vi.useRealTimers();

    const end = renderAt(`/youtube/${lib}/watch/AAAAAAAAAA3?from=feed`, listHandler(videos, {}));
    post(await screen.findByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA3'), { event: 'onStateChange', info: 0 });
    await waitFor(() => { expect(end.calls.filter((c) => c.path.endsWith('/next'))).toHaveLength(1); });
    expect(screen.queryByRole('region', { name: /Up next/u })).toBeNull();
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('without a source asks for no next video', async () => {
    const videos = [video('AAAAAAAAAA1')];
    const { calls } = renderAt(`/youtube/${lib}/watch/AAAAAAAAAA1`, listHandler(videos, {}));
    post(await screen.findByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA1'), { event: 'onStateChange', info: 0 });
    await waitFor(() => { expect(writes(calls)).toHaveLength(1); });
    expect(calls.filter((c) => c.path.endsWith('/next'))).toEqual([]);
  });

  it('falls back to the normal start state when the autoplayed video does not play within 3 s', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    renderAt(`/youtube/${lib}/watch/AAAAAAAAAA2?from=feed&autoplay=1`, listHandler([video('AAAAAAAAAA2')], {}));
    const frame = await screen.findByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA2');
    expect(new URL(frame.src).searchParams.get('autoplay')).toBe('1');
    await act(async () => { await vi.advanceTimersByTimeAsync(2900); });
    expect(new URL(screen.getByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA2').src).searchParams.get('autoplay')).toBe('1');
    await act(async () => { await vi.advanceTimersByTimeAsync(200); });

    expect(new URL(screen.getByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA2').src).searchParams.has('autoplay')).toBe(false);
  });

  it('keeps the autoplayed frame once it plays', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    renderAt(`/youtube/${lib}/watch/AAAAAAAAAA2?from=feed&autoplay=1`, listHandler([video('AAAAAAAAAA2')], {}));
    const frame = await screen.findByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA2');
    post(frame, { event: 'onStateChange', info: 1 });
    await act(async () => { await vi.advanceTimersByTimeAsync(5000); });

    expect(screen.getByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA2')).toBe(frame);
  });
});
