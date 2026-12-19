import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { useState, type ReactNode } from 'react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import type { ItemDetail } from '../ui/items';
import { QueuePanel, type QueueSource } from './queue';
import { useQueue } from './queueSources';

afterEach(cleanup);

beforeAll(async () => {
  await initI18n(['en']);
});

const json = (body: unknown, status = 200) =>
  Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': status === 200 ? 'application/json' : 'application/problem+json' } }));

const card = (id: string, n: number | null, title: string, extra: Record<string, unknown> = {}) => ({
  id,
  title,
  kind: 'episode',
  indexNumber: n,
  parentIndexNumber: 1,
  showTitle: 'Tides',
  runtimeSeconds: 1500,
  poster: null,
  userState: { watched: false, positionTicks: 0 },
  ...extra,
});

const episode = { id: 'e-2', title: 'Second', kind: 'episode', parentId: 'season-1', indexNumber: 2, parentIndexNumber: 1 } as unknown as ItemDetail;
const movie = { id: 'm-1', title: 'Big Buck Bunny', kind: 'movie', parentId: null, indexNumber: null } as unknown as ItemDetail;

function fetchWith(playlist: () => Promise<Response>) {
  return (request: Request) => {
    const path = new URL(request.url).pathname;
    if (path === '/api/v1/items/season-1/children')
      return json([card('e-x', null, 'Special'), card('e-3', 3, 'Third', { userState: { watched: true, positionTicks: 0 } }), card('e-1', 1, 'First'), card('e-2', 2, 'Second')]);
    if (path === '/api/v1/items/season-1') return json({ id: 'season-1', kind: 'season', title: 'Season 1', parentId: 'show-1' });
    if (path === '/api/v1/items/show-1') return json({ id: 'show-1', kind: 'show', title: 'Tides', parentId: null });
    if (path === '/api/v1/playlists/pl-1') return playlist();
    return json({ code: 'request.not_found', status: 404, title: 'x' }, 404);
  };
}

function renderWithRouter(fetch: (request: Request) => Promise<Response>, node: () => ReactNode) {
  const session = { subscribe: () => () => undefined, getState: () => ({ status: 'signedIn' }) } as unknown as AuthSession;
  const app: AppServices = { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events: { subscribe: () => () => undefined } as unknown as EventHub };
  const root = createRootRoute({ component: () => <Outlet /> });
  const play = createRoute({ getParentRoute: () => root, path: '/play/$id', component: () => <>{node()}</> });
  const router = createRouter({ routeTree: root.addChildren([play]), history: createMemoryHistory({ initialEntries: ['/play/x'] }) });
  render(
    <ServicesProvider services={app}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return router;
}

function QueueCard({ item, playlist }: { readonly item: ItemDetail; readonly playlist?: string }) {
  const source = useQueue(item, playlist);
  return source === null ? <p>no queue</p> : <QueuePanel source={source} variant="card" />;
}

const rows = (container: HTMLElement) =>
  [...container.querySelectorAll('li')].map((li) => ({
    number: li.querySelector('.player-queue-number')?.textContent ?? null,
    title: li.querySelector('.player-queue-title')?.lastChild?.textContent,
    state: li.className.replace('player-queue-entry is-', ''),
    current: li.getAttribute('aria-current'),
    href: li.querySelector('a')?.getAttribute('href') ?? null,
  }));

describe('queue sources', () => {
  it('season: every episode by number, without number last, current marked, lower numbers past', async () => {
    renderWithRouter(
      fetchWith(() => json({})),
      () => <QueueCard item={episode} />,
    );
    const aside = await screen.findByRole('complementary', { name: 'List: Season' });
    await waitFor(() => {
      expect(rows(aside)).toEqual([
        { number: '1', title: 'First', state: 'past', current: null, href: '/play/e-1' },
        { number: '2', title: 'Second', state: 'current', current: 'true', href: '/play/e-2' },
        { number: '3', title: 'Third', state: 'upcoming', current: null, href: '/play/e-3' },
        { number: null, title: 'Special', state: 'upcoming', current: null, href: '/play/e-x' },
      ]);
    });
    expect(within(aside).getByRole('heading', { name: 'Season 1' })).toBeDefined();
    expect(within(aside).getByText('4 episodes')).toBeDefined();
    expect([...aside.querySelectorAll('.player-queue-meta')].map((m) => m.textContent)).toEqual(['25 min', '25 min', '25 min · Watched', '25 min']);
  });

  it('playlist: playlist order, current = this item, targets keep ?playlist=', async () => {
    const playlist = {
      id: 'pl-1',
      name: 'Weekend',
      entries: [
        { entryId: 'en-1', item: card('m-1', null, 'Big Buck Bunny', { kind: 'movie', showTitle: null }) },
        { entryId: 'en-2', item: card('e-2', 2, 'Second') },
        { entryId: 'en-3', item: card('e-1', 1, 'First') },
      ],
    };
    renderWithRouter(
      fetchWith(() => json(playlist)),
      () => <QueueCard item={episode} playlist="pl-1" />,
    );
    const aside = await screen.findByRole('complementary', { name: 'List: Playlist' });
    await waitFor(() => {
      expect(rows(aside)).toEqual([
        { number: '1', title: 'Big Buck Bunny', state: 'past', current: null, href: '/play/m-1?playlist=pl-1' },
        { number: '2', title: 'Second', state: 'current', current: 'true', href: '/play/e-2?playlist=pl-1' },
        { number: '3', title: 'First', state: 'upcoming', current: null, href: '/play/e-1?playlist=pl-1' },
      ]);
    });
    expect(within(aside).getByRole('heading', { name: 'Weekend' })).toBeDefined();
    expect(within(aside).getByText('3 titles')).toBeDefined();
    expect(aside.querySelectorAll('.player-queue-meta')[1]?.textContent).toBe('Tides · 25 min');
  });

  it('playlist that answers 404 falls back to the season; a movie without playlist has no queue', async () => {
    renderWithRouter(
      fetchWith(() => json({ code: 'request.not_found', status: 404, title: 'x' }, 404)),
      () => <QueueCard item={episode} playlist="pl-1" />,
    );
    expect(await screen.findByRole('complementary', { name: 'List: Season' })).toBeDefined();
    cleanup();

    renderWithRouter(
      fetchWith(() => json({})),
      () => <QueueCard item={movie} />,
    );
    expect(await screen.findByText('no queue')).toBeDefined();
  });

  it('a playlist error other than 404 shows its text', async () => {
    renderWithRouter(
      fetchWith(() => json({ code: 'test.unknown', status: 403, title: 'x' }, 403)),
      () => <QueueCard item={episode} playlist="pl-1" />,
    );
    const aside = await screen.findByRole('complementary', { name: 'List: Playlist' });
    expect(aside.querySelector('.player-queue-error')?.textContent).toBe('That did not work (HTTP 403). Try again.');
    expect(aside.querySelectorAll('li')).toHaveLength(0);
  });
});

const collection: QueueSource = {
  kind: 'collection',
  buttonLabel: 'Collection',
  eyebrow: 'Collection',
  name: 'Blender Open Movies',
  sub: '2 titles',
  entries: [
    { key: 'a', number: '2008', title: 'Big Buck Bunny', meta: '10 min', image: null, state: 'current', target: { id: 'm-1' } },
    { key: 'b', number: '2010', title: 'Sintel', meta: '15 min', image: null, state: 'upcoming', target: null },
  ],
  actions: [
    <button key="x" type="button">
      From the start
    </button>,
  ],
  error: 'The guide is not available.',
};

function Overlay() {
  const [open, setOpen] = useState(true);
  return open ? (
    <QueuePanel
      source={collection}
      variant="overlay"
      id="q"
      onClose={() => {
        setOpen(false);
      }}
    />
  ) : (
    <p>closed</p>
  );
}

describe('QueuePanel', () => {
  it('renders a hand-built collection source; an entry without target is no link; error and actions show', async () => {
    renderWithRouter(
      () => json({}),
      () => <Overlay />,
    );
    const region = await screen.findByRole('region', { name: 'List: Collection' });
    expect(rows(region)).toEqual([
      { number: '2008', title: 'Big Buck Bunny', state: 'current', current: 'true', href: '/play/m-1' },
      { number: '2010', title: 'Sintel', state: 'upcoming', current: null, href: null },
    ]);
    expect(within(region).getAllByRole('link')).toHaveLength(1);
    expect(within(region).getByText('The guide is not available.')).toBeDefined();
    expect(within(region).getByRole('button', { name: 'From the start' })).toBeDefined();
    expect(within(region).queryAllByRole('heading')).toEqual([]);
    expect(region.querySelector('.player-queue-name')?.textContent).toBe('Blender Open Movies');
  });

  it('a list without pickable entries takes the keyboard focus itself, a list with links does not', async () => {
    const programs: QueueSource = { ...collection, entries: collection.entries.map((e) => ({ ...e, target: null })) };
    renderWithRouter(
      () => json({}),
      () => (
        <>
          <QueuePanel source={programs} variant="card" />
          <QueuePanel source={collection} variant="overlay" id="q" />
        </>
      ),
    );
    const card = await screen.findByRole('complementary', { name: 'List: Collection' });
    const region = screen.getByRole('region', { name: 'List: Collection' });
    expect(card.querySelector('ol')?.getAttribute('tabindex')).toBe('0');
    expect(region.querySelector('ol')?.getAttribute('tabindex')).toBeNull();
  });

  it('entries without an action render only their item; an action follows the item, outside its link', async () => {
    const withAction: QueueSource = {
      ...collection,
      entries: collection.entries.map((e) => ({ ...e, action: <button type="button">{`Act on ${e.title}`}</button> })),
    };
    const shape = (root: HTMLElement) =>
      [...root.querySelectorAll('li')].map((li) => ({ className: li.className, children: [...li.children].map((c) => `${c.tagName}.${c.className}`) }));
    renderWithRouter(
      () => json({}),
      () => (
        <>
          <QueuePanel source={collection} variant="card" />
          <QueuePanel source={withAction} variant="overlay" id="q" />
        </>
      ),
    );
    const card = await screen.findByRole('complementary', { name: 'List: Collection' });
    expect(shape(card)).toEqual([
      { className: 'player-queue-entry is-current', children: ['A.player-queue-item'] },
      { className: 'player-queue-entry is-upcoming', children: ['DIV.player-queue-item'] },
    ]);
    const region = screen.getByRole('region', { name: 'List: Collection' });
    expect(shape(region)).toEqual([
      { className: 'player-queue-entry is-current has-action', children: ['A.player-queue-item', 'DIV.player-queue-action'] },
      { className: 'player-queue-entry is-upcoming has-action', children: ['DIV.player-queue-item', 'DIV.player-queue-action'] },
    ]);
    expect(within(region).getByRole('button', { name: 'Act on Big Buck Bunny' }).closest('a')).toBeNull();
  });

  it('the overlay closes on its close button and after picking an entry', async () => {
    renderWithRouter(
      () => json({}),
      () => <Overlay />,
    );
    const close = await screen.findByRole('button', { name: 'Close list' });
    expect([close.className, close.textContent, close.getAttribute('data-tip'), close.getAttribute('data-tip-pos'), close.querySelector('path')?.getAttribute('d')]).toEqual(['icon-button player-icon', '', 'Close list', 'below', iconPaths.cross]);
    fireEvent.click(close);
    expect(await screen.findByText('closed')).toBeDefined();
    cleanup();

    const router = renderWithRouter(
      () => json({}),
      () => <Overlay />,
    );
    fireEvent.click(await screen.findByRole('link', { name: /Big Buck Bunny/ }));
    await waitFor(() => {
      expect(router.state.location.pathname).toBe('/play/m-1');
    });
    expect(screen.getByText('closed')).toBeDefined();
  });
});
