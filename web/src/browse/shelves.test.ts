import { act, renderHook } from '@testing-library/react';
import { afterEach, describe, expect, it } from 'vitest';
import type { HomeView } from '../ui/items';
import { isShelfOn, readShelves, shelfHubs, useShelves, writeShelves } from './shelves';

type Hub = HomeView['hubs'][number];

const hub = (key: string, libraryId: string | null = null): Hub => ({ key, libraryId, items: [] });

function memoryStorage(initial: Record<string, string> = {}) {
  const data = new Map(Object.entries(initial));
  return {
    data,
    getItem: (key: string) => data.get(key) ?? null,
    setItem: (key: string, value: string) => {
      data.set(key, value);
    },
  };
}

describe('shelfHubs', () => {
  it('drops hubs of switched-off sections and keeps every library row of the others', () => {
    const hubs = [hub('featured'), hub('continue-watching'), hub('recently-added', 'a'), hub('recently-added', 'b'), hub('watchlist')];

    const visible = shelfHubs(hubs, { 'continue-watching': false, watchlist: false });

    expect(visible.map((h) => `${h.key}:${h.libraryId ?? ''}`)).toEqual(['featured:', 'recently-added:a', 'recently-added:b']);
  });

  it('keeps hubs without a section switch, e.g. ones a newer server adds', () => {
    expect(shelfHubs([hub('something-new')], { featured: false }).map((h) => h.key)).toEqual(['something-new']);
  });
});

describe('readShelves / writeShelves', () => {
  it('keeps the choice per person', () => {
    const storage = memoryStorage();
    writeShelves('alice', { watchlist: false }, storage);
    writeShelves('bob', { featured: false }, storage);

    expect(readShelves('alice', storage)).toEqual({ watchlist: false });
    expect(readShelves('bob', storage)).toEqual({ featured: false });
    expect(readShelves('carol', storage)).toEqual({});
  });

  it('ignores unknown keys and non-boolean values', () => {
    const storage = memoryStorage({ 'snugshelf-shelves-alice': JSON.stringify({ watchlist: false, 'next-up': 'no', bogus: false }) });

    expect(readShelves('alice', storage)).toEqual({ watchlist: false });
  });

  it('treats unreadable or non-object storage as everything on', () => {
    expect(readShelves('alice', memoryStorage({ 'snugshelf-shelves-alice': '{nope' }))).toEqual({});
    expect(readShelves('alice', memoryStorage({ 'snugshelf-shelves-alice': 'null' }))).toEqual({});
    expect(readShelves('alice', memoryStorage({ 'snugshelf-shelves-alice': '[false]' }))).toEqual({});
  });
});

describe('useShelves', () => {
  afterEach(() => {
    localStorage.clear();
  });

  it('switches a section off for the signed-in person only and remembers it', () => {
    const { result } = renderHook(() => useShelves('alice'));
    act(() => {
      result.current.set('watchlist', false);
    });

    expect(isShelfOn(result.current.choice, 'watchlist')).toBe(false);
    expect(isShelfOn(result.current.choice, 'featured')).toBe(true);
    expect(renderHook(() => useShelves('alice')).result.current.choice).toEqual({ watchlist: false });
    expect(renderHook(() => useShelves('bob')).result.current.choice).toEqual({});
  });

  it('changes nothing before the person is known', () => {
    const { result } = renderHook(() => useShelves(undefined));
    act(() => {
      result.current.set('watchlist', false);
    });

    expect(result.current.choice).toEqual({});
    expect(localStorage.length).toBe(0);
  });
});
