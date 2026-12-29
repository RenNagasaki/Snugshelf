import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router';
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import type { ServerEvent } from '../events/sse';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import type { NotificationView } from './model';
import { NotificationBell } from './NotificationBell';
import { withLibraryApi } from '../ui/testLibraryTypes';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(cleanup);

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

const recent = new Date(Date.now() - 5 * 60_000).toISOString();

const entry = (id: string, kind: string, extra: Partial<NotificationView> = {}): NotificationView => ({
  id,
  kind,
  createdAt: recent,
  read: false,
  title: 'Dark',
  target: { itemId: null, libraryId: null, kind: null, catalogueId: null },
  details: {},
  ...extra,
});

const episode = (id: string, n: string) =>
  entry(id, 'episode-on-shelf', { target: { itemId: `ep-${n}`, libraryId: 'lib', kind: null, catalogueId: null }, details: { showId: 'show-1', season: '1', episode: n } });

interface Box {
  items: NotificationView[];
  unread: number;
}

function renderBell(box: Box, libraries: readonly unknown[] = []) {
  const calls: string[] = [];
  const fetch = (request: Request) => {
    const url = new URL(request.url);
    calls.push(`${request.method} ${url.pathname}${url.search}`);
    if (request.method === 'GET') return Promise.resolve(json({ items: box.items, unread: box.unread, nextBefore: null }));
    return Promise.resolve(new Response(null, { status: 204 }));
  };
  const listeners = new Set<(event: ServerEvent) => void>();
  const events = { subscribe: (l: (event: ServerEvent) => void) => (listeners.add(l), () => listeners.delete(l)) } as unknown as EventHub;
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryApi(fetch, libraries) }), events };
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const root = createRootRoute({
    component: () => (
      <>
        <button type="button">outside</button>
        <NotificationBell />
        <Outlet />
      </>
    ),
  });
  const home = createRoute({ getParentRoute: () => root, path: '/', component: () => <h2>home</h2> });
  const item = createRoute({ getParentRoute: () => root, path: '/item/$id', component: () => <h2>item page</h2> });
  const discover = createRoute({ getParentRoute: () => root, path: '/discover/$kind/$catalogueId', component: () => <h2>discover page</h2> });
  const library = createRoute({ getParentRoute: () => root, path: '/library/$id', component: () => <h2>library page</h2> });
  const router = createRouter({ routeTree: root.addChildren([home, item, discover, library]), history: createMemoryHistory({ initialEntries: ['/'] }) });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={queryClient}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  const emit = (type: string, data: unknown) => {
    act(() => {
      for (const l of listeners) l({ id: undefined, type, data: JSON.stringify(data) });
    });
  };
  return { calls, emit, router };
}

const writes = (calls: readonly string[]) => calls.filter((c) => !c.startsWith('GET'));

describe('NotificationBell (D155)', () => {
  it('shows the unread count in the name and caps the badge at 99+', async () => {
    renderBell({ items: [], unread: 120 });

    const bell = await screen.findByRole('button', { name: 'Notifications, 120 unread' });

    expect(bell.parentElement?.querySelector('.notification-badge')?.textContent).toBe('99+');
  });

  it('shows no badge without unread entries', async () => {
    renderBell({ items: [entry('a', 'request-available', { read: true })], unread: 0 });

    const bell = await screen.findByRole('button', { name: 'Notifications' });

    expect(bell.parentElement?.querySelector('.notification-badge')).toBeNull();
  });

  it('opens a focused panel that keeps the focus inside and closes on Escape back to the bell', async () => {
    renderBell({ items: [entry('a', 'request-available', { target: { itemId: null, libraryId: null, kind: 'movie', catalogueId: 'tmdb:603' }, title: 'The Matrix' })], unread: 1 });
    const bell = await screen.findByRole('button', { name: 'Notifications, 1 unread' });

    fireEvent.click(bell);
    const panel = await screen.findByRole('dialog', { name: 'Notifications' });
    expect(document.activeElement).toBe(panel);
    expect(bell.getAttribute('aria-expanded')).toBe('true');
    await within(panel).findByRole('link', { name: 'The Matrix is now on the shelf.' });

    const markAll = within(panel).getByRole('button', { name: 'Mark all read' });
    expect([markAll.textContent, markAll.getAttribute('data-tip'), markAll.querySelector('path')?.getAttribute('d')]).toEqual(['', 'Mark all read', iconPaths.checkAll]);
    const markRead = within(panel).getByRole('button', { name: 'Mark as read' });
    expect([markRead.textContent, markRead.getAttribute('data-tip'), markRead.querySelector('path')?.getAttribute('d')]).toEqual(['', 'Mark as read', iconPaths.check]);
    const remove = within(panel).getByRole('button', { name: 'Delete notification' });
    remove.focus();
    fireEvent.keyDown(remove, { key: 'Tab' });
    expect(document.activeElement).toBe(markAll);
    fireEvent.keyDown(markAll, { key: 'Tab', shiftKey: true });
    expect(document.activeElement).toBe(remove);

    fireEvent.keyDown(remove, { key: 'Escape' });
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(bell);

    fireEvent.click(bell);
    fireEvent.click(within(await screen.findByRole('dialog')).getByRole('button', { name: 'Close notifications' }));
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(bell);
  });

  it('groups the episodes of one show and day, opening the group marks every unread entry read', async () => {
    const { calls, router } = renderBell({ items: [episode('n2', '2'), episode('n1', '1'), entry('r', 'request-available', { read: true, details: { quality: '4k' }, target: { itemId: 'movie-1', libraryId: 'lib', kind: 'movie', catalogueId: 'tmdb:603' } })], unread: 2 });
    fireEvent.click(await screen.findByRole('button', { name: 'Notifications, 2 unread' }));
    const panel = await screen.findByRole('dialog');

    const rows = await within(panel).findAllByRole('listitem');
    expect(rows.map((r) => within(r).getAllByRole('link')[0]?.textContent)).toEqual(['Dark: 2 new episodes are now on the shelf.', 'Dark is now on the shelf in 4K.']);
    expect(within(rows[0] as HTMLElement).getByRole('time').textContent).toBe('5 minutes ago');
    expect(within(rows[1] as HTMLElement).queryByRole('button', { name: 'Mark as read' })).toBeNull();

    fireEvent.click(within(rows[0] as HTMLElement).getByRole('link'));

    await waitFor(() => {
      expect(writes(calls)).toEqual(['POST /api/v1/notifications/n2/read', 'POST /api/v1/notifications/n1/read']);
    });
    await waitFor(() => {
      expect(router.state.location.pathname).toBe('/item/show-1');
    });
  });

  it('names the sender and the note of a recommendation and links to the Discover title', async () => {
    const discover = { itemId: null, libraryId: null, kind: 'movie' as const, catalogueId: 'tmdb:603' };
    renderBell({
      items: [
        entry('a', 'recommendation', { title: 'The Matrix', target: discover, details: { fromName: 'Ada', note: 'Watch it at night' } }),
        entry('b', 'recommendation', { title: 'Heat', target: { ...discover, catalogueId: 'tmdb:949' }, details: {} }),
      ],
      unread: 2,
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Notifications, 2 unread' }));
    const panel = await screen.findByRole('dialog');

    const links = (await within(panel).findAllByRole('listitem')).map((r) => within(r).getAllByRole('link')[0]);
    expect(links.map((l) => l?.textContent)).toEqual(['Ada recommends The Matrix to you: “Watch it at night”', 'Someone recommends Heat to you.']);
    expect(links[0]?.getAttribute('href')).toBe('/discover/movie/tmdb%3A603');
  });

  it('shows a new YouTube video with the line of the server, the play icon and the link to its watch page', async () => {
    const youTube = (id: string, extra: Partial<NotificationView>) =>
      entry(id, 'snugshelf.youtube:video', { target: { itemId: null, libraryId: 'yt-lib', kind: null, catalogueId: null }, ...extra });
    renderBell(
      {
        items: [
          youTube('full', { title: 'Episode 12', text: 'Neues Video von Kurzgesagt: Episode 12', details: { videoId: 'abcDEF12345', channelTitle: 'Kurzgesagt' } }),
          youTube('noTitle', { title: null, text: 'New video from a subscribed channel', details: { videoId: 'abcDEF12346' } }),
          youTube('noVideo', { title: 'Episode 13', text: 'New video from Kurzgesagt: Episode 13', details: { channelTitle: 'Kurzgesagt' } }),
          youTube('nothing', { title: null, text: null }),
        ],
        unread: 4,
      },
      [{ id: 'yt-lib', name: 'Tube', type: 'youtube', deletingAt: null }],
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Notifications, 4 unread' }));
    const panel = await screen.findByRole('dialog');
    const rows = await within(panel).findAllByRole('listitem');

    // The library link leads to the feed once the libraries are loaded.
    await waitFor(() => {
      expect(rows.map((r) => within(r).getAllByRole('link').map((l) => [l.textContent, l.getAttribute('href')]))).toEqual([
        [['Neues Video von Kurzgesagt: Episode 12', '/youtube/yt-lib/watch/abcDEF12345']],
        [['New video from a subscribed channel', '/youtube/yt-lib/watch/abcDEF12346']],
        [['New video from Kurzgesagt: Episode 13', '/youtube/yt-lib']],
        [['A title', '/youtube/yt-lib']],
      ]);
    });
    expect(rows.map((r) => r.querySelector('.notification-icon path')?.getAttribute('d'))).toEqual(rows.map(() => iconPaths.play));
  });

  it('a single episode leads to the episode, mark read sends only that entry', async () => {
    const box: Box = { items: [episode('n1', '4')], unread: 1 };
    const { calls } = renderBell(box);
    fireEvent.click(await screen.findByRole('button', { name: 'Notifications, 1 unread' }));

    const link = await screen.findByRole('link', { name: 'Dark: season 1, episode 4 is now on the shelf.' });
    expect(link.getAttribute('href')).toBe('/item/ep-4');
    const markRead = screen.getByRole('button', { name: 'Mark as read' });
    markRead.focus();
    box.items = [{ ...episode('n1', '4'), read: true }];
    box.unread = 0;
    fireEvent.click(markRead);

    await waitFor(() => {
      expect(writes(calls)).toEqual(['POST /api/v1/notifications/n1/read']);
    });
    // The pressed button is gone with the refetch: the focus goes back to the panel, so Escape still closes it.
    await waitFor(() => {
      expect(screen.queryByRole('button', { name: 'Mark as read' })).toBeNull();
    });
    expect(document.activeElement).toBe(screen.getByRole('dialog'));
  });

  it('marks all read and deletes a group in two steps', async () => {
    const box: Box = { items: [episode('n2', '2'), episode('n1', '1')], unread: 2 };
    const { calls } = renderBell(box);
    fireEvent.click(await screen.findByRole('button', { name: 'Notifications, 2 unread' }));
    await screen.findByRole('link', { name: 'Dark: 2 new episodes are now on the shelf.' });

    fireEvent.click(screen.getByRole('button', { name: 'Mark all read' }));
    await waitFor(() => {
      expect(writes(calls)).toEqual(['POST /api/v1/notifications/read-all']);
    });

    fireEvent.click(screen.getByRole('button', { name: 'Delete notification' }));
    expect(writes(calls)).toHaveLength(1);
    box.items = [];
    box.unread = 0;
    fireEvent.click(screen.getByRole('button', { name: 'Yes, delete' }));

    await waitFor(() => {
      expect(writes(calls).slice(1)).toEqual(['DELETE /api/v1/notifications/n2', 'DELETE /api/v1/notifications/n1']);
    });
    expect(await screen.findByText('Nothing new here.')).toBeTruthy();
  });

  it('reloads the box on the notification event from another device', async () => {
    const box: Box = { items: [], unread: 0 };
    const { emit } = renderBell(box);
    await screen.findByRole('button', { name: 'Notifications' });

    box.items = [entry('a', 'episode-aired', { details: { season: '2', episode: '3', airDate: '2026-12-10' }, target: { itemId: null, libraryId: null, kind: 'show', catalogueId: 'tmdb:95396' } })];
    box.unread = 1;
    emit('notification', { userId: 'u1', change: 'created', notificationId: 'a' });

    const bell = await screen.findByRole('button', { name: 'Notifications, 1 unread' });
    fireEvent.click(bell);
    const link = await screen.findByRole('link', { name: 'Dark: season 2, episode 3 has aired.' });
    expect(link.getAttribute('href')).toBe('/discover/show/tmdb%3A95396');
  });

  it('reports and blocks the sender of a recommendation, other kinds have no such actions', async () => {
    const recommendation = entry('n1', 'recommendation', {
      title: 'Heat',
      target: { itemId: 'item-1', libraryId: null, kind: 'movie', catalogueId: 'tmdb:949' },
      details: { recommendationId: 'rec-1', fromUserId: 'anna', fromName: 'Anna', note: 'Rude note.' },
    });
    const { calls } = renderBell({ items: [recommendation, entry('n2', 'request-available', { title: 'Alien' })], unread: 2 });
    fireEvent.click(await screen.findByRole('button', { name: 'Notifications, 2 unread' }));
    const panel = await screen.findByRole('dialog', { name: 'Notifications' });
    const [first, second] = within(panel).getAllByRole('listitem');
    if (first === undefined || second === undefined) throw new Error('rows missing');
    expect(within(second).queryByRole('button', { name: /Report|Block/ })).toBeNull();

    fireEvent.click(within(first).getByRole('button', { name: 'Report note by Anna' }));
    fireEvent.click(within(first).getByRole('button', { name: 'Yes, report' }));
    await within(first).findByText('Reported. The admins will take a look.');
    fireEvent.click(within(first).getByRole('button', { name: 'Block Anna' }));
    fireEvent.click(within(first).getByRole('button', { name: 'Yes, block' }));

    await waitFor(() => {
      expect(writes(calls)).toEqual(['POST /api/v1/recommendations/rec-1/report', 'PUT /api/v1/users/me/blocks/anna']);
    });
    expect(screen.getByRole('dialog', { name: 'Notifications' })).toBeTruthy();
  });

  it('names the source of a new feed entry and links it only into a library this WebUI draws', async () => {
    const target = (libraryId: string) => ({ itemId: null, libraryId, kind: null, catalogueId: null });
    renderBell(
      {
        items: [
          entry('a', 'feed-entry', { title: 'Episode 3', text: 'server line', target: target('lib-m'), details: { entryId: 'e3', sourceTitle: 'Pod Weekly' } }),
          entry('b', 'feed-entry', { title: 'Episode 4', target: target('lib-b'), details: { entryId: 'e4', sourceTitle: 'Pod Weekly' } }),
          entry('c', 'feed-entry', { title: 'Episode 5', target: target('lib-m'), details: { entryId: 'e5' } }),
        ],
        unread: 3,
      },
      [
        { id: 'lib-m', name: 'Movies', type: 'movies', deletingAt: null },
        { id: 'lib-b', name: 'Books', type: 'books', deletingAt: null },
      ],
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Notifications, 3 unread' }));
    const panel = await screen.findByRole('dialog', { name: 'Notifications' });

    await waitFor(() => {
      expect(within(panel).getByText('New in Pod Weekly: Episode 4').tagName).toBe('SPAN');
    });
    expect(within(panel).getByRole('link', { name: 'New in Pod Weekly: Episode 3' }).getAttribute('href')).toBe('/library/lib-m');
    expect(within(panel).getByRole('link', { name: 'Episode 5' }).getAttribute('href')).toBe('/library/lib-m');
  });

  it('renders an addon kind with its server line and links it only into a library this WebUI draws', async () => {
    const book = (id: string, extra: Partial<NotificationView>) => entry(id, 'org.example.books:new-book', { title: 'Dune', ...extra });
    const target = (over: Partial<NotificationView['target']>) => ({ itemId: null, libraryId: null, kind: null, catalogueId: null, ...over });
    const { router } = renderBell(
      {
        items: [
          book('a', { text: 'New book on your shelf: Dune', target: target({ itemId: 'book-1', libraryId: 'lib-m' }) }),
          book('b', { text: 'New book on your shelf: Emma', target: target({ itemId: 'book-2', libraryId: 'lib-b' }) }),
          book('c', { text: null, title: 'Persuasion', target: target({ libraryId: 'lib-m' }) }),
        ],
        unread: 3,
      },
      [
        { id: 'lib-m', name: 'Movies', type: 'movies', deletingAt: null },
        { id: 'lib-b', name: 'Books', type: 'books', deletingAt: null },
      ],
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Notifications, 3 unread' }));
    const panel = await screen.findByRole('dialog', { name: 'Notifications' });
    // The libraries load after the list: until then nothing is known to be hidden.
    await waitFor(() => {
      expect(within(panel).getByText('New book on your shelf: Emma').tagName).toBe('SPAN');
    });
    expect(within(panel).getByRole('link', { name: 'New book on your shelf: Dune' }).getAttribute('href')).toBe('/item/book-1');
    expect(within(panel).getByRole('link', { name: 'Persuasion' }).getAttribute('href')).toBe('/library/lib-m');
    fireEvent.click(within(panel).getByRole('link', { name: 'New book on your shelf: Dune' }));
    await waitFor(() => {
      expect(router.state.location.pathname).toBe('/item/book-1');
    });
  });
});
