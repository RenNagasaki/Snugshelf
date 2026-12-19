import { itemSlotProps } from '../item/slots';
import { QueryClient, QueryClientProvider, useQuery } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import { itemKeys, type ItemCard, type ItemDetail, type UserState } from '../ui/items';
import { CardWatchlistAction, ItemStateActions } from './ItemStateActions';
import { isWatched, optimisticState, ratingToStars, starsToRating, emptyPatch } from './state';

const state: UserState = { watched: false, playCount: 0, favorite: false, watchlist: false, rating: null, lastPlayedAt: null, positionTicks: 5, unwatchedCount: null };

describe('state', () => {
  it('Sterne ↔ Bewertung in 20er-Schritten', () => {
    expect(starsToRating(1)).toBe(20);
    expect(starsToRating(5)).toBe(100);
    expect(starsToRating(7)).toBe(100);
    expect(ratingToStars(null)).toBe(0);
    expect(ratingToStars(80)).toBe(4);
    expect(ratingToStars(50)).toBe(3);
  });

  it('gesehen: Film über watched, Serie über unwatchedCount', () => {
    expect(isWatched('movie', { ...state, watched: true })).toBe(true);
    expect(isWatched('show', { ...state, unwatchedCount: 0 })).toBe(true);
    expect(isWatched('show', { ...state, unwatchedCount: 2 })).toBe(false);
    expect(isWatched('season', state)).toBe(false);
  });

  it('vermuteter Stand: null bleibt, clearRating entfernt', () => {
    const watched = optimisticState('movie', state, { ...emptyPatch, watched: true });
    expect(watched).toMatchObject({ watched: true, playCount: 1, positionTicks: 0, favorite: false });
    expect(optimisticState('movie', { ...state, rating: 60 }, { ...emptyPatch, clearRating: true }).rating).toBeNull();
    expect(optimisticState('show', { ...state, unwatchedCount: 4 }, { ...emptyPatch, watched: true }).unwatchedCount).toBe(0);
    expect(optimisticState('show', { ...state, unwatchedCount: 0 }, { ...emptyPatch, watched: false }).unwatchedCount).toBe(0);
    expect(optimisticState('movie', state, emptyPatch)).toEqual(state);
    expect(optimisticState('show', state, { ...emptyPatch, watchlist: true }).watchlist).toBe(true);
  });
});

function services(fetch: (request: Request) => Promise<Response>, auth: AuthState): AppServices {
  const session = { subscribe: () => () => undefined, getState: () => auth } as unknown as AuthSession;
  return { baseUrl: '/base', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events: {} as unknown as EventHub };
}

const signedIn: AuthState = { status: 'signedIn', userId: 'u1', role: 'user', deviceId: 'd1' };
const json = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }));
const detail = { id: 'item-1', kind: 'movie', title: 'Big Buck Bunny', externalIds: {}, userState: state } as unknown as ItemDetail;

/** Rendert die Knöpfe mit dem Item aus dem Cache, damit die optimistische Anzeige sichtbar wird. */
function renderDetail(fetch: (request: Request) => Promise<Response>, auth: AuthState = signedIn) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
  client.setQueryData(itemKeys.detail('item-1'), detail);
  function FromCache() {
    const item = useQuery({ queryKey: itemKeys.detail('item-1'), queryFn: () => detail });
    return item.data === undefined ? null : <ItemStateActions {...itemSlotProps(item.data)} />;
  }
  render(
    <ServicesProvider services={services(fetch, auth)}>
      <QueryClientProvider client={client}>
        <FromCache />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return client;
}

afterEach(() => {
  cleanup();
});

describe('ItemStateActions', () => {
  beforeAll(async () => {
    await initI18n(['en']);
  });

  it('sendet den Patch, zeigt den Stand sofort und übernimmt die Antwort', async () => {
    const bodies: unknown[] = [];
    let release: () => void = () => undefined;
    const answered = new Promise<void>((resolve) => {
      release = resolve;
    });
    const client = renderDetail(async (request) => {
      bodies.push(await request.json());
      await answered;
      return json({ ...state, watched: true, playCount: 2, positionTicks: 0 });
    });
    fireEvent.click(screen.getByRole('button', { name: 'Watched' }));
    // Vor der Antwort: schon gedrückt (optimistisch).
    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'Watched' }).getAttribute('aria-pressed')).toBe('true');
    });
    expect(client.getQueryData<ItemDetail>(itemKeys.detail('item-1'))?.userState.playCount).toBe(1);
    expect(client.getQueryData<ItemDetail>(itemKeys.detail('item-1'))?.userState.positionTicks).toBe(0);
    release();
    await waitFor(() => {
      expect(client.getQueryData<ItemDetail>(itemKeys.detail('item-1'))?.userState.playCount).toBe(2);
    });
    expect(bodies).toEqual([{ watched: true, favorite: null, rating: null, clearRating: null, watchlist: null }]);
  });

  it('Merkliste: sendet nur watchlist und zeigt den Knopf gedrückt (D122)', async () => {
    const bodies: unknown[] = [];
    renderDetail(async (request) => {
      bodies.push(await request.json());
      return json({ ...state, watchlist: true });
    });
    fireEvent.click(screen.getByRole('button', { name: 'To-watch shelf' }));
    await waitFor(() => {
      expect(screen.getByRole('button', { name: 'To-watch shelf' }).getAttribute('aria-pressed')).toBe('true');
    });
    expect(bodies).toEqual([{ watched: null, favorite: null, rating: null, clearRating: null, watchlist: true }]);
  });

  it('zeigt die Schalter und das Entfernen der Bewertung als Symbolknöpfe mit dem bisherigen Namen', async () => {
    const bodies: unknown[] = [];
    renderDetail(async (request) => {
      bodies.push(await request.json());
      return json({ ...state, rating: 80 });
    });
    const look = (name: string) => {
      const button = screen.getByRole('button', { name });
      return [button.textContent, button.getAttribute('data-tip'), button.getAttribute('aria-pressed'), button.querySelector('path')?.getAttribute('d')];
    };
    expect(look('Watched')).toEqual(['', 'Watched', 'false', iconPaths.check]);
    expect(look('Top shelf')).toEqual(['', 'Top shelf', 'false', iconPaths.heart]);
    expect(look('To-watch shelf')).toEqual(['', 'To-watch shelf', 'false', iconPaths.bookmark]);
    expect(screen.queryByRole('button', { name: 'Remove rating' })).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: '4 stars' }));
    const clear = await screen.findByRole('button', { name: 'Remove rating' });
    expect([clear.textContent, clear.getAttribute('data-tip'), clear.querySelector('path')?.getAttribute('d')]).toEqual(['', 'Remove rating', iconPaths.cross]);
    fireEvent.click(clear);
    await waitFor(() => {
      expect(bodies).toHaveLength(2);
    });
    expect(bodies[1]).toEqual({ watched: null, favorite: null, rating: null, clearRating: true, watchlist: null });
  });

  it('nimmt den Stand bei einem Fehler zurück und zeigt den Text', async () => {
    const client = renderDetail(() => json({ code: 'item.state_too_large', status: 400, title: 'x' }, 400));
    fireEvent.click(screen.getByRole('button', { name: '4 stars' }));
    expect(await screen.findByText(/Too many episodes at once/)).toBeDefined();
    expect(client.getQueryData<ItemDetail>(itemKeys.detail('item-1'))?.userState.rating).toBeNull();
    expect(screen.getByRole('button', { name: '4 stars' }).getAttribute('aria-pressed')).toBe('false');
  });

  it('nicht angemeldet: nichts', () => {
    renderDetail(() => json({}), { status: 'signedOut', revoked: false });
    expect(screen.queryByRole('button')).toBeNull();
  });
});

describe('CardWatchlistAction', () => {
  beforeAll(async () => {
    await initI18n(['en']);
  });

  it('ist ein Symbolknopf der Karte, gedrückt und gefüllt, sobald der Titel im Merkregal steht', async () => {
    const bodies: unknown[] = [];
    const card = { id: 'item-1', kind: 'movie', title: 'Big Buck Bunny', userState: state } as unknown as ItemCard;
    render(
      <ServicesProvider
        services={services(async (request) => {
          bodies.push(await request.json());
          return json({ ...state, watchlist: true });
        }, signedIn)}
      >
        <QueryClientProvider client={new QueryClient()}>
          <CardWatchlistAction card={card} />
        </QueryClientProvider>
      </ServicesProvider>,
    );
    const button = screen.getByRole('button', { name: 'Put Big Buck Bunny on the to-watch shelf' });
    expect([button.className, button.textContent, button.getAttribute('aria-pressed'), button.getAttribute('data-tip')]).toEqual([
      'icon-button card-action',
      '',
      'false',
      'Put Big Buck Bunny on the to-watch shelf',
    ]);
    expect(button.querySelector('path')?.getAttribute('d')).toBe(iconPaths.bookmark);
    expect(button.querySelector('svg')?.getAttribute('fill')).toBe('none');
    expect(button.hasAttribute('title')).toBe(false);
    fireEvent.click(button);
    await waitFor(() => {
      expect(bodies).toEqual([{ watched: null, favorite: null, rating: null, clearRating: null, watchlist: true }]);
    });
  });
});
