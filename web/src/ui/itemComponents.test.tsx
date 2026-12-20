import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRoute, createRouter, Outlet, RouterProvider } from '@tanstack/react-router';
import { act, cleanup, render, screen, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import type { ServerEvent } from '../events/sse';
import { initI18n } from '../i18n';
import { collectSlots, ItemSlotsContext, type CardSlotProps, type ItemSlotProps, type ItemSlots } from '../item/slots';
import { ItemPage } from '../pages/item';
import { posterTone } from './Image';
import type { ItemCard, ItemDetail } from './items';
import { cardSubtitle, PosterCard } from './PosterCard';
import { gridColumns, gridRows, VirtualGrid } from './VirtualGrid';
import { withLibraryApi } from './testLibraryTypes';

const userState = { watched: false, playCount: 0, favorite: false, watchlist: false, rating: null, lastPlayedAt: null, positionTicks: 0, unwatchedCount: null };

function card(over: Partial<ItemCard> = {}): ItemCard {
  return {
    id: 'item-1',
    libraryId: 'lib-1',
    kind: 'movie',
    title: 'Big Buck Bunny',
    year: 2008,
    indexNumber: null,
    parentIndexNumber: null,
    showId: null,
    showTitle: null,
    poster: { id: 'img-1', kind: 'poster', url: 'api/v1/images/img-1?st=abc', blurHash: null },
    userState,
    ...over,
  };
}

function services(fetch: (request: Request) => Promise<Response>, listeners = new Set<(event: ServerEvent) => void>()): AppServices {
  const events = {
    subscribe: (listener: (event: ServerEvent) => void) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
  } as unknown as EventHub;
  return { baseUrl: '/base', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryApi(fetch) }), events };
}

/** Rendert `content` unter einem Router mit `/item/$id`, damit Links und Navigation gehen. */
function renderWithRouter(content: (id: string) => ReactNode, slots: ItemSlots, app: AppServices, path = '/item/item-1') {
  const root = createRootRoute({
    component: () => (
      <ItemSlotsContext.Provider value={collectSlots([slots])}>
        <Outlet />
      </ItemSlotsContext.Provider>
    ),
  });
  const itemRoute = createRoute({
    getParentRoute: () => root,
    path: '/item/$id',
    component: function R() {
      const { id } = itemRoute.useParams();
      return <>{content(id)}</>;
    },
  });
  const router = createRouter({ routeTree: root.addChildren([itemRoute]), history: createMemoryHistory({ initialEntries: [path] }) });
  render(
    <ServicesProvider services={app}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return router;
}

afterEach(() => {
  cleanup();
});

const json = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }));

describe('PosterCard', () => {
  beforeAll(async () => {
    await initI18n(['en']);
  });

  it('Untertitel: Jahr, Staffel mit Serie, Episode mit Code', () => {
    expect(cardSubtitle(card())).toBe('2008');
    expect(cardSubtitle(card({ kind: 'season', showTitle: 'Show' }))).toBe('Show');
    expect(cardSubtitle(card({ kind: 'episode', showTitle: 'Show', parentIndexNumber: 1, indexNumber: 2 }))).toBe('Show · S01E02');
  });

  it('zeigt Poster mit srcset, Link zur Detailseite, Marken und cardActions', async () => {
    const Action = ({ card: c }: CardSlotProps) => <button type="button">act {c.title}</button>;
    renderWithRouter(
      () => <PosterCard card={card({ userState: { ...userState, watched: true, favorite: true } })} />,
      { cardActions: [{ order: 10, Component: Action }] },
      services(() => json({})),
    );
    const link = await screen.findByRole('link');
    expect(link.getAttribute('href')).toBe('/item/item-1');
    const img = link.querySelector('img');
    expect(img?.getAttribute('src')).toBe('/base/api/v1/images/img-1?st=abc&w=320');
    expect(img?.getAttribute('srcset')).toContain('/base/api/v1/images/img-1?st=abc&w=1920 1920w');
    expect(screen.getAllByText('Watched').length).toBeGreaterThan(0);
    expect(screen.getAllByText('On the top shelf').length).toBeGreaterThan(0);
    expect(screen.getByRole('button', { name: 'act Big Buck Bunny' })).toBeDefined();
  });

  it('Lösch-Hinweis aus deleteAt, sonst keiner (M4)', async () => {
    renderWithRouter(() => <PosterCard card={card({ deleteAt: '2030-01-02T12:00:00Z' })} />, {}, services(() => json({})));
    expect(await screen.findByText(`Will be deleted on ${new Date('2030-01-02T12:00:00Z').toLocaleDateString('en')}`)).toBeDefined();
    cleanup();
    renderWithRouter(() => <PosterCard card={card()} />, {}, services(() => json({})));
    await screen.findByRole('link');
    expect(screen.queryByText(/Will be deleted/)).toBeNull();
  });

  it('ohne Marken keine Liste, ungesehene Episoden einer Serie als Zahl', async () => {
    renderWithRouter(() => <PosterCard card={card({ kind: 'show', poster: null, userState: { ...userState, unwatchedCount: 3 } })} />, {}, services(() => json({})));
    expect((await screen.findAllByText('3 unwatched episodes')).length).toBeGreaterThan(0);
    expect(screen.queryByRole('img')).toBeNull();
    const fallback = document.querySelector('.media-fallback');
    expect(fallback?.getAttribute('aria-hidden')).toBe('true');
    expect(fallback?.textContent).toBe(card({}).title);
    expect(fallback?.classList.contains(`poster-tone-${String(posterTone(card({}).title))}`)).toBe(true);
    expect(screen.getByRole('link', { name: new RegExp(`^${card({}).title}`) })).toBeTruthy();
    expect(screen.getAllByText(card({}).title).filter((el) => !el.classList.contains('sr-only') && el.closest('[aria-hidden="true"]') === null)).toEqual([]);
  });

  it('posterTone: fest je Titel und immer eine der acht Flächen', () => {
    expect(posterTone('Alpha Browse')).toBe(posterTone('Alpha Browse'));
    const tones = new Set(['', 'a', 'Alpha', 'Beta', 'Gamma', 'Delta', 'Ω', 'x'.repeat(500)].map(posterTone));
    for (const tone of tones) expect(tone >= 1 && tone <= 8).toBe(true);
    expect(tones.size).toBeGreaterThan(1);
  });

  it('Fortschritt nur angefangen, nicht gesehen und mit Laufzeit (positionTicks zu runtimeSeconds)', async () => {
    const started = { ...userState, positionTicks: 30 * 60 * 10_000_000 };
    renderWithRouter(() => <PosterCard card={card({ runtimeSeconds: 7200, userState: started })} />, {}, services(() => json({})));
    const bar = await screen.findByRole('progressbar', { name: '25 % watched' });
    expect(bar.getAttribute('value')).toBe('25');
    cleanup();
    for (const over of [
      { runtimeSeconds: 7200, userState: { ...started, watched: true } },
      { runtimeSeconds: 7200, userState },
      { runtimeSeconds: null, userState: started },
    ]) {
      renderWithRouter(() => <PosterCard card={card(over)} />, {}, services(() => json({})));
      await screen.findByRole('link');
      expect(screen.queryByRole('progressbar')).toBeNull();
      cleanup();
    }
  });
});

describe('VirtualGrid', () => {
  it('Spalten und Zeilen', () => {
    expect(gridColumns(0, 160, 16)).toBe(1);
    expect(gridColumns(1000, 160, 16)).toBe(5);
    expect(gridColumns(100, 160, 16)).toBe(1);
    expect(gridRows([1, 2, 3, 4, 5], 2)).toEqual([[1, 2], [3, 4], [5]]);
  });

  it('rendert nur die ersten Zeilen und meldet das Ende', () => {
    let ends = 0;
    const items = Array.from({ length: 1000 }, (_, i) => `n${String(i)}`);
    render(
      <VirtualGrid
        items={items}
        getKey={(x) => x}
        renderItem={(x) => <span>{x}</span>}
        label="Items"
        initialWidth={1000}
        onEndReached={() => {
          ends++;
        }}
      />,
    );
    const shown = screen.getAllByRole('listitem');
    expect(shown.length).toBeGreaterThan(0);
    expect(shown.length).toBeLessThan(200);
    expect(shown[0]?.getAttribute('aria-setsize')).toBe('1000');
    expect(ends).toBe(0);
  });
});

describe('ItemPage (Platzhalter)', () => {
  const detail = { id: 'item-1', title: 'Big Buck Bunny', externalIds: {} } as unknown as ItemDetail;

  it('lädt das Item, zeigt den Titel und rendert actions und panels', async () => {
    const requests: string[] = [];
    const Action = ({ title }: ItemSlotProps) => <button type="button">state {title.name}</button>;
    const Panel = ({ title }: ItemSlotProps) => <p>panel {title.itemId}</p>;
    renderWithRouter(
      (id) => <ItemPage key={id} id={id} />,
      { actions: [{ order: 10, Component: Action }], panels: [{ order: 10, Component: Panel }] },
      services((request) => {
        requests.push(new URL(request.url).pathname);
        return json(detail);
      }),
    );
    expect(await screen.findByRole('heading', { name: 'Big Buck Bunny' })).toBeDefined();
    expect(screen.getByRole('button', { name: 'state Big Buck Bunny' })).toBeDefined();
    expect(screen.getByText('panel item-1')).toBeDefined();
    await waitFor(() => {
      expect(requests).toEqual(['/api/v1/items/item-1', '/api/v1/items/item-1/play-target']);
    });
  });

  it('leitet bei item-merged auf das Ziel um', async () => {
    const listeners = new Set<(event: ServerEvent) => void>();
    const router = renderWithRouter(
      (id) => <ItemPage key={id} id={id} />,
      {},
      services((request) => json({ ...detail, id: request.url.endsWith('item-2') ? 'item-2' : 'item-1', title: request.url.endsWith('item-2') ? 'Ziel' : 'Alt' }), listeners),
    );
    expect(await screen.findByRole('heading', { name: 'Alt' })).toBeDefined();
    act(() => {
      for (const l of listeners) l({ id: undefined, type: 'item-merged', data: JSON.stringify({ fromItemId: 'item-1', itemId: 'item-2', libraryId: 'lib-1' }) });
    });
    expect(await screen.findByRole('heading', { name: 'Ziel' })).toBeDefined();
    expect(router.state.location.pathname).toBe('/item/item-2');
  });

  it('zeigt den Fehler des Servers', async () => {
    renderWithRouter((id) => <ItemPage key={id} id={id} />, {}, services(() => json({ code: 'item.not_found', status: 404, title: 'x' }, 404)));
    expect(await screen.findByText('This item does not exist.')).toBeDefined();
  });
});
