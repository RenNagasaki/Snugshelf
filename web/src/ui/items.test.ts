import { QueryClient } from '@tanstack/react-query';
import { describe, expect, it, vi } from 'vitest';
import { applyItemEvent, applyUserState, ProgressEventType, containsItem, imageUrl, itemKeys, mapCards, withoutLibraries, type ItemCard, type UserState } from './items';

const state: UserState = { watched: false, playCount: 0, favorite: false, watchlist: false, rating: null, lastPlayedAt: null, positionTicks: 0, unwatchedCount: null };

function card(id: string, libraryId = 'lib-1'): ItemCard {
  return {
    id,
    libraryId,
    kind: 'movie',
    title: id,
    year: 2008,
    indexNumber: null,
    parentIndexNumber: null,
    showId: null,
    showTitle: null,
    poster: null,
    userState: state,
  };
}

const event = (type: string, data: object) => ({ id: undefined, type, data: JSON.stringify(data) });

function seeded() {
  const client = new QueryClient();
  client.setQueryData(itemKeys.list('lib-1'), { items: [card('a'), card('b')], nextCursor: null });
  client.setQueryData(itemKeys.list('lib-2'), { items: [card('c', 'lib-2')], nextCursor: null });
  client.setQueryData(itemKeys.home(), { hubs: [{ key: 'recent', libraryId: 'lib-1', items: [card('a')] }] });
  client.setQueryData(itemKeys.detail('a'), card('a'));
  client.setQueryData(itemKeys.detail('c'), card('c', 'lib-2'));
  client.setQueryData(['users', 'me'], { name: 'x' });
  return client;
}

const invalid = (client: QueryClient, key: readonly unknown[]) => client.getQueryState(key)?.isInvalidated ?? false;

describe('items', () => {
  it('mapCards findet Karten in Seite, Home, unendlichen Abfragen und Detail und lässt Unverändertes gleich', () => {
    const page = { items: [card('a')], nextCursor: null };
    const infinite = { pages: [page], pageParams: [null] };
    expect(containsItem(infinite, new Set(['a']))).toBe(true);
    expect(containsItem({ hubs: [{ items: [card('x')] }] }, new Set(['x']))).toBe(true);
    expect(containsItem(card('d'), new Set(['d']))).toBe(true);
    expect(containsItem(page, new Set(['z']))).toBe(false);
    expect(mapCards(infinite, (c) => c)).toBe(infinite);
  });

  it('applyUserState setzt den Status in jeder Abfrage mit dem Item, sonst nichts', () => {
    const client = seeded();
    const before = client.getQueryData(itemKeys.list('lib-2'));
    applyUserState(client, 'a', { ...state, watched: true });
    expect(client.getQueryData<{ items: ItemCard[] }>(itemKeys.list('lib-1'))?.items[0]?.userState.watched).toBe(true);
    expect(client.getQueryData<{ items: ItemCard[] }>(itemKeys.list('lib-1'))?.items[1]?.userState.watched).toBe(false);
    expect(client.getQueryData<{ hubs: { items: ItemCard[] }[] }>(itemKeys.home())?.hubs[0]?.items[0]?.userState.watched).toBe(true);
    expect(client.getQueryData<ItemCard>(itemKeys.detail('a'))?.userState.watched).toBe(true);
    expect(client.getQueryData(itemKeys.list('lib-2'))).toBe(before);
  });

  it('item verwirft Listen der Bibliothek, Home und das Detail, nicht fremde Bibliotheken', () => {
    const client = seeded();
    applyItemEvent(client, event('item', { itemId: 'a', libraryId: 'lib-1' }));
    expect(invalid(client, itemKeys.list('lib-1'))).toBe(true);
    expect(invalid(client, itemKeys.home())).toBe(true);
    expect(invalid(client, itemKeys.detail('a'))).toBe(true);
    expect(invalid(client, itemKeys.list('lib-2'))).toBe(false);
    expect(invalid(client, itemKeys.detail('c'))).toBe(false);
    expect(invalid(client, ['users', 'me'])).toBe(false);
  });

  it('item-merged entfernt das alte Detail', () => {
    const client = seeded();
    applyItemEvent(client, event('item-merged', { fromItemId: 'a', itemId: 'b', libraryId: 'lib-1' }));
    expect(client.getQueryData(itemKeys.detail('a'))).toBeUndefined();
    expect(invalid(client, itemKeys.list('lib-1'))).toBe(true);
  });

  it('item-state verwirft Abfragen mit den Items und Home (Merkliste, D122)', () => {
    const client = seeded();
    applyItemEvent(client, event('item-state', { itemIds: ['c'] }));
    expect(invalid(client, itemKeys.list('lib-2'))).toBe(true);
    expect(invalid(client, itemKeys.detail('c'))).toBe(true);
    expect(invalid(client, itemKeys.list('lib-1'))).toBe(false);
    expect(invalid(client, itemKeys.home())).toBe(true);
  });

  it('item-state ohne Items verwirft nichts', () => {
    const client = seeded();
    applyItemEvent(client, event('item-state', { itemIds: [] }));
    expect(invalid(client, itemKeys.home())).toBe(false);
  });

  it('cleanup-candidate verwirft Abfragen mit dem Item und Home', () => {
    const client = seeded();
    applyItemEvent(client, event('cleanup-candidate', { itemId: 'c', libraryId: 'lib-2', state: 'pending', deleteAt: '2030-01-02T00:00:00Z' }));
    expect(invalid(client, itemKeys.detail('c'))).toBe(true);
    expect(invalid(client, itemKeys.home())).toBe(true);
    expect(invalid(client, itemKeys.list('lib-1'))).toBe(false);
  });

  it('library-changed verwirft Listen und Details der Bibliothek, Home und Suche', () => {
    const client = seeded();
    applyItemEvent(client, event('library-changed', { libraryId: 'lib-2' }));
    expect(invalid(client, itemKeys.list('lib-2'))).toBe(true);
    expect(invalid(client, itemKeys.detail('c'))).toBe(true);
    expect(invalid(client, itemKeys.home())).toBe(true);
    expect(invalid(client, itemKeys.list('lib-1'))).toBe(false);
    expect(invalid(client, itemKeys.detail('a'))).toBe(false);
  });

  it('progress setzt Position und Gesehen in jede Karte des Items, ohne Netz', () => {
    const client = seeded();
    const other = client.getQueryData(itemKeys.list('lib-2'));
    applyItemEvent(client, event(ProgressEventType, { sessionId: 's', itemId: 'a', positionTicks: 1_500_000_000, paused: false, watched: false }));
    expect(client.getQueryData<{ items: ItemCard[] }>(itemKeys.list('lib-1'))?.items[0]?.userState.positionTicks).toBe(1_500_000_000);
    expect(client.getQueryData<{ hubs: { items: ItemCard[] }[] }>(itemKeys.home())?.hubs[0]?.items[0]?.userState.positionTicks).toBe(1_500_000_000);
    expect(client.getQueryData<ItemCard>(itemKeys.detail('a'))?.userState.positionTicks).toBe(1_500_000_000);
    expect(client.getQueryData(itemKeys.list('lib-2'))).toBe(other);
    expect(invalid(client, itemKeys.list('lib-1'))).toBe(false);
    expect(invalid(client, itemKeys.detail('a'))).toBe(false);
  });

  it('zehn progress-Events verwerfen Home höchstens einmal', () => {
    const client = seeded();
    const spy = vi.spyOn(client, 'invalidateQueries');
    for (let i = 1; i <= 10; i++)
      applyItemEvent(client, event(ProgressEventType, { sessionId: 's', itemId: 'a', positionTicks: 1_200_000_000 + i * 100_000_000, paused: false, watched: false }));
    expect(spy).toHaveBeenCalledTimes(1);
    expect(spy).toHaveBeenCalledWith({ queryKey: itemKeys.home() });
  });

  it('progress verwirft Home beim Gesehen-Wechsel, nicht bei gleicher Zugehörigkeit', () => {
    const client = seeded();
    applyItemEvent(client, event(ProgressEventType, { sessionId: 's', itemId: 'a', positionTicks: 0, paused: false, watched: false }));
    expect(invalid(client, itemKeys.home())).toBe(false);
    applyItemEvent(client, event(ProgressEventType, { sessionId: 's', itemId: 'a', positionTicks: 0, paused: false, watched: true }));
    expect(invalid(client, itemKeys.home())).toBe(true);
    expect(client.getQueryData<ItemCard>(itemKeys.detail('a'))?.userState.watched).toBe(true);
  });

  it('fremde Typen und unlesbare Daten ändern nichts', () => {
    const client = seeded();
    applyItemEvent(client, { id: undefined, type: 'item', data: 'kein json' });
    applyItemEvent(client, event('job', { itemId: 'a' }));
    expect(invalid(client, itemKeys.list('lib-1'))).toBe(false);
  });

  it('imageUrl setzt Http:BaseUrl davor und hängt die Breite an', () => {
    expect(imageUrl('', 'api/v1/images/1?st=x', 320)).toBe('/api/v1/images/1?st=x&w=320');
    expect(imageUrl('/media', 'api/v1/images/1', 160)).toBe('/media/api/v1/images/1?w=160');
    expect(imageUrl('/media', 'api/v1/images/1')).toBe('/media/api/v1/images/1');
  });
});

describe('card filter of libraries this WebUI does not draw (m8-ext decision 7)', () => {
  const hidden = new Set(['lib-b']);

  it('drops cards of a hidden library from pages, hubs and search results and keeps the containers', () => {
    const page = { pages: [{ items: [card('m1'), card('b1', 'lib-b')], nextCursor: 'x' }, { items: [card('b2', 'lib-b')], nextCursor: null }], pageParams: [null, 'x'] };
    const out = withoutLibraries(page, hidden);
    expect(out.pages.map((p) => p.items.map((c) => c.id))).toEqual([['m1'], []]);
    expect(out.pageParams).toEqual([null, 'x']);
    const search = { items: [card('b1', 'lib-b'), card('m1')], episodes: [card('b2', 'lib-b')], people: [{ id: 'p1' }] };
    expect(withoutLibraries(search, hidden)).toEqual({ items: [card('m1')], episodes: [], people: [{ id: 'p1' }] });
  });

  it('drops hubs and collections of a hidden library, and entries that carry a hidden card in item', () => {
    const home = { hubs: [{ key: 'recently-added', libraryId: 'lib-b', items: [card('b1', 'lib-b')] }, { key: 'continue-watching', libraryId: null, items: [card('b2', 'lib-b'), card('m1')] }] };
    expect(withoutLibraries(home, hidden)).toEqual({ hubs: [{ key: 'continue-watching', libraryId: null, items: [card('m1')] }] });
    const playlist = { id: 'p', entries: [{ entryId: 'e1', item: card('b1', 'lib-b') }, { entryId: 'e2', item: card('m1') }] };
    expect(withoutLibraries(playlist, hidden).entries.map((e) => e.entryId)).toEqual(['e2']);
    const recommendations = [{ id: 'r1', item: card('b1', 'lib-b') }, { id: 'r2', item: null }, { id: 'r3', item: card('m1') }];
    expect(withoutLibraries(recommendations, hidden).map((r) => r.id)).toEqual(['r2', 'r3']);
  });

  it('returns the same objects when nothing is hidden or nothing matches', () => {
    const page = { items: [card('m1')], nextCursor: null };
    expect(withoutLibraries(page, new Set())).toBe(page);
    expect(withoutLibraries(page, hidden)).toBe(page);
    const mixed = { a: { items: [card('m1')] }, b: { items: [card('b1', 'lib-b')] } };
    const out = withoutLibraries(mixed, hidden);
    expect(out.a).toBe(mixed.a);
    expect(out.b.items).toEqual([]);
    expect(withoutLibraries<unknown>(undefined, hidden)).toBeUndefined();
  });
});
