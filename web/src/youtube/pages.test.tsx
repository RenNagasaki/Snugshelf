import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider, type AnyRouter } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import type { YouTubeChannelView, YouTubeLibraryView, YouTubeVideoView } from './api';
import { parseYouTubeLibrarySearch } from './search';
import { YouTubeLibraryPage } from './YouTubeLibraryPage';
import { YouTubeWatchPage } from './YouTubeWatchPage';

const iconOf = (button: HTMLElement) => [button.textContent, button.getAttribute('data-tip'), button.querySelector('path')?.getAttribute('d')];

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
const user: AuthState = { status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd1' };

const library = (over: Partial<YouTubeLibraryView> = {}): YouTubeLibraryView => ({
  libraryId: lib,
  name: 'Kanäle',
  handlesSupported: false,
  importAvailable: false,
  ...over,
});

const channel = (channelId: string, title: string, over: Partial<YouTubeChannelView> = {}): YouTubeChannelView => ({
  channelId,
  title,
  followedAt: '2026-12-01T00:00:00Z',
  lastFetchedAt: null,
  feedFailing: false,
  ...over,
});

const video = (videoId: string, over: Partial<YouTubeVideoView> = {}): YouTubeVideoView => ({
  videoId,
  title: `Video ${videoId}`,
  channelId: 'UCaaaaaaaaaaaaaaaaaaaaaa',
  channelTitle: 'Werkstatt',
  publishedAt: '2026-12-10T12:00:00Z',
  thumbUrl: `https://i.ytimg.com/vi/${videoId}/hqdefault.jpg`,
  unavailable: false,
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
    validateSearch: parseYouTubeLibrarySearch,
    component: function Page() {
      const { libraryId } = libraryRoute.useParams();
      return <YouTubeLibraryPage libraryId={libraryId} search={libraryRoute.useSearch()} />;
    },
  });
  const watchRoute = createRoute({
    getParentRoute: () => root,
    path: '/youtube/$libraryId/watch/$videoId',
    component: function Page() {
      const { libraryId, videoId } = watchRoute.useParams();
      return <YouTubeWatchPage libraryId={libraryId} videoId={videoId} />;
    },
  });
  const router: AnyRouter = createRouter({ routeTree: root.addChildren([libraryRoute, watchRoute]), history: createMemoryHistory({ initialEntries: [path] }) });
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

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('library page', () => {
  it('follows the typed inputs in one call, keeps the refused ones in the field and names their reason', async () => {
    let channels = [channel('UCaaaaaaaaaaaaaaaaaaaaaa', 'Werkstatt')];
    const { calls } = renderAt(`/youtube/${lib}`, (call) => {
      if (call.path === base) return json(library());
      if (call.path === `${base}/channels` && call.method === 'GET') return json(channels);
      if (call.path === `${base}/videos`) return json({ items: [], nextBefore: null });
      if (call.path === `${base}/channels` && call.method === 'POST') {
        channels = [...channels, channel('UCbbbbbbbbbbbbbbbbbbbbbb', 'Garten')];
        return json({
          results: [
            { input: 'UCbbbbbbbbbbbbbbbbbbbbbb', channel: channels[1], code: null },
            { input: '@werkstatt', channel: null, code: 'youtube.handle_needs_key' },
          ],
        });
      }
      return undefined;
    });

    expect(await screen.findByText(/Handles \(@name\) need a YouTube API key/u)).toBeDefined();
    const form = screen.getByRole('form', { name: 'Follow channels' });
    fireEvent.change(within(form).getByLabelText('Channels to follow'), { target: { value: 'UCbbbbbbbbbbbbbbbbbbbbbb\n@werkstatt\nUCbbbbbbbbbbbbbbbbbbbbbb' } });
    fireEvent.click(within(form).getByRole('button', { name: 'Follow' }));

    const failures = await screen.findByRole('alert', { name: 'Channels that could not be followed' });
    expect(failures.textContent).toBe('@werkstatt: Handles (@name) only work with a YouTube API key. Use the channel link with UC… or ask an admin to store a key under Integrations.');
    expect(screen.getByRole('status').textContent).toBe('You now follow 1 channel.');
    expect(within(form).getByLabelText<HTMLTextAreaElement>('Channels to follow').value).toBe('@werkstatt');
    expect(writes(calls)).toEqual([{ method: 'POST', path: `${base}/channels`, body: { channels: ['UCbbbbbbbbbbbbbbbbbbbbbb', '@werkstatt'] } }]);
    expect(await screen.findByRole('button', { name: 'Unfollow Garten' })).toBeDefined();
  });

  it('refuses more than 100 inputs before sending', async () => {
    const { calls } = renderAt(`/youtube/${lib}`, (call) => {
      if (call.path === base) return json(library({ handlesSupported: true }));
      if (call.path === `${base}/channels`) return json([]);
      if (call.path === `${base}/videos`) return json({ items: [], nextBefore: null });
      return undefined;
    });
    const field = await screen.findByLabelText('Channels to follow');
    const inputs = Array.from({ length: 101 }, (_, i) => `@channel${String(i)}`);
    fireEvent.change(field, { target: { value: inputs.join('\n') } });

    expect(screen.getByText('At most 100 channels at once.')).toBeDefined();
    expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Follow' }).disabled).toBe(true);
    expect(writes(calls)).toEqual([]);
  });

  it('pages the feed with the cursor, filters by channel and toggles watched in place', async () => {
    const { calls } = renderAt(`/youtube/${lib}`, (call) => {
      if (call.path === base) return json(library());
      if (call.path === `${base}/channels`) return json([channel('UCaaaaaaaaaaaaaaaaaaaaaa', 'Werkstatt'), channel('UCbbbbbbbbbbbbbbbbbbbbbb', 'Garten', { feedFailing: true })]);
      if (call.path === `${base}/videos`) {
        const query = new URLSearchParams(call.query);
        if (query.get('channel') === 'UCbbbbbbbbbbbbbbbbbbbbbb') return json({ items: [video('BBBBBBBBBB1', { channelTitle: 'Garten' })], nextBefore: null });
        return query.get('before') === 'c1' ? json({ items: [video('AAAAAAAAAA2')], nextBefore: null }) : json({ items: [video('AAAAAAAAAA1')], nextBefore: 'c1' });
      }
      if (call.path === `${base}/videos/AAAAAAAAAA2/state`) return json(video('AAAAAAAAAA2', { watched: true }));
      return undefined;
    });

    expect(await screen.findByText('Video AAAAAAAAAA1')).toBeDefined();
    expect(screen.getByText('Feed unreachable')).toBeDefined();
    fireEvent.click(screen.getByRole('button', { name: 'Load more' }));
    const toggle = await screen.findByRole('button', { name: 'Mark Video AAAAAAAAAA2 as watched' });
    expect(screen.queryByRole('button', { name: 'Load more' })).toBeNull();
    fireEvent.click(toggle);
    const pressed = await screen.findByRole('button', { name: 'Watched: Video AAAAAAAAAA2 – mark as unwatched' });
    expect(pressed.getAttribute('aria-pressed')).toBe('true');
    expect(writes(calls)).toEqual([{ method: 'PUT', path: `${base}/videos/AAAAAAAAAA2/state`, body: { watched: true } }]);

    fireEvent.click(screen.getByRole('button', { name: 'Garten' }));
    expect(await screen.findByRole('heading', { name: 'Latest videos from Garten' })).toBeDefined();
    expect(await screen.findByText('Video BBBBBBBBBB1')).toBeDefined();
    expect(screen.queryByText('Video AAAAAAAAAA1')).toBeNull();
    expect(screen.getByRole('link', { name: 'Video BBBBBBBBBB1' }).getAttribute('href')).toBe(`/youtube/${lib}/watch/BBBBBBBBBB1`);
  });

  it('offers the import only when configured and starts it at the URL the server built', async () => {
    const assigned: string[] = [];
    const original = window.location;
    Object.defineProperty(window, 'location', { configurable: true, value: { origin: original.origin, href: original.href, pathname: original.pathname, search: original.search, hash: original.hash, assign: (url: string) => assigned.push(url) } });
    try {
      renderAt(`/youtube/${lib}`, (call) => {
        if (call.path === base) return json(library({ importAvailable: true }));
        if (call.path === `${base}/channels`) return json([]);
        if (call.path === `${base}/videos`) return json({ items: [], nextBefore: null });
        if (call.path === '/api/v1/youtube/oauth/start' && call.query === `?libraryId=${lib}`) return json({ url: 'https://accounts.google.com/o/oauth2/v2/auth?state=s' });
        return undefined;
      });
      fireEvent.click(await screen.findByRole('button', { name: 'Import from YouTube' }));
      await waitFor(() => { expect(assigned).toEqual(['https://accounts.google.com/o/oauth2/v2/auth?state=s']); });
    } finally {
      Object.defineProperty(window, 'location', { configurable: true, value: original });
    }
  });

  it('follows the chosen subscriptions of an import, skips followed ones and fetches the list once', async () => {
    const { calls, router } = renderAt(`/youtube/${lib}?import=imp-1`, (call) => {
      if (call.path === base) return json(library({ importAvailable: true }));
      if (call.path === `${base}/channels` && call.method === 'GET') return json([channel('UCaaaaaaaaaaaaaaaaaaaaaa', 'Werkstatt')]);
      if (call.path === `${base}/videos`) return json({ items: [], nextBefore: null });
      if (call.path === '/api/v1/youtube/oauth/import/imp-1')
        return json({
          libraryId: lib,
          channels: [
            { channelId: 'UCaaaaaaaaaaaaaaaaaaaaaa', title: 'Werkstatt' },
            { channelId: 'UCbbbbbbbbbbbbbbbbbbbbbb', title: 'Garten' },
            { channelId: 'UCcccccccccccccccccccccc', title: 'Küche' },
          ],
        });
      if (call.path === `${base}/channels` && call.method === 'POST')
        return json({ results: [{ input: 'UCcccccccccccccccccccccc', channel: channel('UCcccccccccccccccccccccc', 'Küche'), code: null }] });
      return undefined;
    });

    const panel = await screen.findByRole('region', { name: 'Your YouTube subscriptions' });
    expect(within(panel).queryByLabelText('Werkstatt')).toBeNull();
    fireEvent.click(await within(panel).findByLabelText('Garten'));
    expect(iconOf(within(panel).getByRole('button', { name: 'Discard' }))).toEqual(['', 'Discard', iconPaths.cross]);
    expect(within(panel).queryByRole('button', { name: 'Done' })).toBeNull();
    fireEvent.click(within(panel).getByRole('button', { name: 'Follow 1 channel' }));
    await within(panel).findByText('You now follow 1 channel.');
    expect(within(panel).queryByRole('button', { name: 'Discard' })).toBeNull();
    expect(iconOf(within(panel).getByRole('button', { name: 'Done' }))).toEqual(['', 'Done', iconPaths.check]);
    fireEvent.click(within(panel).getByRole('button', { name: 'Done' }));

    await waitFor(() => { expect(router.state.location.search).toEqual({}); });
    expect(writes(calls)).toEqual([{ method: 'POST', path: `${base}/channels`, body: { channels: ['UCcccccccccccccccccccccc'] } }]);
    expect(calls.filter((c) => c.path === '/api/v1/youtube/oauth/import/imp-1')).toHaveLength(1);
  });

  it('names a failed sign-in and an expired import', async () => {
    renderAt(`/youtube/${lib}?import=gone&importError=youtube.oauth_denied`, (call) => {
      if (call.path === base) return json(library({ importAvailable: true }));
      if (call.path === `${base}/channels`) return json([]);
      if (call.path === `${base}/videos`) return json({ items: [], nextBefore: null });
      if (call.path === '/api/v1/youtube/oauth/import/gone') return problem('youtube.import_not_found', 404);
      return undefined;
    });
    expect(await screen.findByText('The sign-in with Google was cancelled. Nothing was imported.')).toBeDefined();
    expect(await screen.findByText('This subscription list expired or was already used. Start the import again.')).toBeDefined();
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
        return json({ ...current, watched: body.watched ?? current.watched, positionSeconds: body.positionSeconds ?? current.positionSeconds });
      }
      if (call.path === `${base}/videos/${current.videoId}/unavailable`) return new Response(null, { status: 204 });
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
      call.path === `${base}/channels` || call.path === `${base}/videos` ? json(call.path.endsWith('videos') ? { items: [], nextBefore: null } : []) : watchHandler(video('AAAAAAAAAA1'))(call),
    );
    const frame = await screen.findByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA1');
    post(frame, { event: 'infoDelivery', info: { currentTime: 7.8, duration: 100 } });
    await act(async () => {
      await router.navigate({ to: '/youtube/$libraryId', params: { libraryId: lib } });
    });

    await waitFor(() => { expect(writes(calls)).toEqual([{ method: 'PUT', path: `${base}/videos/AAAAAAAAAA1/state`, body: { positionSeconds: 7 } }]); });
    expect(screen.queryByTitle('YouTube player: Video AAAAAAAAAA1')).toBeNull();
  });

  it('marks a removed video unavailable and links a refused embed to YouTube', async () => {
    const first = renderAt(`/youtube/${lib}/watch/AAAAAAAAAA1`, watchHandler(video('AAAAAAAAAA1')));
    post(await screen.findByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA1'), { event: 'onError', info: 100 });
    expect((await screen.findByRole('alert')).textContent).toBe('This video was removed or made private.');
    await waitFor(() => { expect(writes(first.calls)).toEqual([{ method: 'POST', path: `${base}/videos/AAAAAAAAAA1/unavailable`, body: undefined }]); });
    cleanup();

    const second = renderAt(`/youtube/${lib}/watch/AAAAAAAAAA2`, watchHandler(video('AAAAAAAAAA2')));
    post(await screen.findByTitle<HTMLIFrameElement>('YouTube player: Video AAAAAAAAAA2'), { event: 'onError', info: 150 });
    const alert = await screen.findByRole('alert');
    expect(within(alert).getByRole('link', { name: 'Open on YouTube' }).getAttribute('href')).toBe('https://www.youtube.com/watch?v=AAAAAAAAAA2');
    expect(writes(second.calls)).toEqual([]);
  });

  it('shows a video the server knows as unavailable without a frame', async () => {
    renderAt(`/youtube/${lib}/watch/AAAAAAAAAA1`, watchHandler(video('AAAAAAAAAA1', { unavailable: true })));
    expect((await screen.findByRole('alert')).textContent).toBe('This video was removed or made private.');
    expect(document.querySelector('iframe')).toBeNull();
  });
});
