import { describe, expect, it } from 'vitest';
import { applyOrder, maxSidebarKeys, mergeForSave, moveBy, moveTo, resetOrder, targetIndex } from './order';

const links = (...keys: string[]) => keys.map((key) => ({ key }));
const keysOf = (list: readonly { readonly key: string }[]) => list.map((l) => l.key);

describe('applyOrder', () => {
  it('keeps the default order without a saved order', () => {
    expect(keysOf(applyOrder(links('home', 'discover', 'playlists'), []))).toEqual(['home', 'discover', 'playlists']);
  });

  it('puts saved keys first in saved order, the rest after them in default order', () => {
    expect(keysOf(applyOrder(links('home', 'discover', 'playlists'), ['playlists', 'home']))).toEqual(['playlists', 'home', 'discover']);
  });

  it('ignores saved keys without a link and appends a new library after the saved ones', () => {
    expect(keysOf(applyOrder(links('home', 'library:a', 'library:new', 'playlists'), ['app:queue', 'playlists', 'library:a', 'home']))).toEqual([
      'playlists',
      'library:a',
      'home',
      'library:new',
    ]);
  });
});

describe('mergeForSave', () => {
  it('keeps a foreign key between its neighbours after a move', () => {
    expect(mergeForSave(['discover', 'home', 'playlists'], ['home', 'app:queue', 'discover', 'playlists'])).toEqual([
      'discover',
      'app:queue',
      'home',
      'playlists',
    ]);
  });

  it('appends visible keys the saved order did not know', () => {
    expect(mergeForSave(['playlists', 'home', 'library:new'], ['home', 'playlists'])).toEqual(['playlists', 'home', 'library:new']);
  });

  it('is the visible order when nothing was saved', () => {
    expect(mergeForSave(['b', 'a'], [])).toEqual(['b', 'a']);
  });

  it('returns exactly the first 200 keys of the merged list', () => {
    const visible = Array.from({ length: 205 }, (_, i) => `k${String(i)}`);
    const merged = mergeForSave(visible, []);
    expect(merged).toHaveLength(maxSidebarKeys);
    expect(merged).toEqual(visible.slice(0, 200));
  });
});

describe('resetOrder', () => {
  it('keeps only the saved keys this client has no link for', () => {
    expect(resetOrder(['home', 'discover'], ['discover', 'app:queue', 'home'])).toEqual(['app:queue']);
    expect(resetOrder(['home'], [])).toEqual([]);
  });
});

describe('moveBy and moveTo', () => {
  const keys = ['a', 'b', 'c'];

  it('moves by one and clamps at both ends', () => {
    expect(moveBy(keys, 'a', 1)).toEqual(['b', 'a', 'c']);
    expect(moveBy(keys, 'c', -1)).toEqual(['a', 'c', 'b']);
    expect(moveBy(keys, 'a', -1)).toEqual(['a', 'b', 'c']);
    expect(moveBy(keys, 'c', 1)).toEqual(['a', 'b', 'c']);
  });

  it('moves to the first and the last place', () => {
    expect(moveTo(keys, 'c', 'first')).toEqual(['c', 'a', 'b']);
    expect(moveTo(keys, 'a', 'last')).toEqual(['b', 'c', 'a']);
  });

  it('leaves the list unchanged for an unknown key', () => {
    expect(moveBy(keys, 'x', 1)).toEqual(keys);
    expect(moveTo([], 'x', 'first')).toEqual([]);
  });
});

describe('targetIndex', () => {
  const rows = [0, 40, 80, 120].map((top) => ({ top, height: 40 }));

  it('counts the other rows whose midpoint lies above the point', () => {
    expect(targetIndex(rows, 1, 5)).toBe(0);
    expect(targetIndex(rows, 0, 105)).toBe(2);
    expect(targetIndex(rows, 0, 500)).toBe(3);
    expect(targetIndex(rows, 3, 60)).toBe(1);
  });
});
