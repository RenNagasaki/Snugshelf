import { describe, expect, it } from 'vitest';
import { facetQuery, jumpTo, letterCounts, letters, parseGridSearch, showsResolutionFilter, topKind, updateGridSearch } from './gridState';
import { gridTarget, rowTarget } from './keyboard';
import { libraryTypesByName } from '../ui/testLibraryTypes';

describe('URL-Zustand des Rasters', () => {
  it('nimmt nur bekannte Werte und lässt Standards weg', () => {
    expect(parseGridSearch({})).toEqual({});
    expect(parseGridSearch({ sort: 'title', desc: false, watched: 'x', resolution: '4k', yearFrom: 12, genre: ' ' })).toEqual({});
    expect(parseGridSearch({ sort: 'year', desc: true, watched: false, resolution: 'uhd', yearFrom: '1990', yearTo: 2000, genre: 'Drama' })).toEqual({
      sort: 'year',
      desc: true,
      watched: false,
      resolution: 'uhd',
      yearFrom: 1990,
      yearTo: 2000,
      genre: 'Drama',
    });
  });

  it('person filter: only uuids, distinct, at most 10, a role only with people, kept in the facets', () => {
    const id = (n: number) => `0193a5d0-0000-7000-8000-${String(n).padStart(12, '0')}`;
    expect(parseGridSearch({ personId: [id(1), 'nope', id(1).toUpperCase(), id(2)], role: 'director' })).toEqual({ personId: [id(1), id(2)], role: 'director' });
    expect(parseGridSearch({ personId: id(3), role: 'writer' })).toEqual({ personId: [id(3)] });
    expect(parseGridSearch({ role: 'cast' })).toEqual({});
    expect(parseGridSearch({ personId: Array.from({ length: 12 }, (_, n) => id(n)) }).personId).toHaveLength(10);
    expect(facetQuery({ personId: [id(1)], role: 'cast', sort: 'year' })).toEqual({ personId: [id(1)], role: 'cast' });
  });

  it('kennt den Sprung nur mit Sortierung nach Titel', () => {
    expect(parseGridSearch({ startAt: 'm' })).toEqual({ startAt: 'M' });
    expect(parseGridSearch({ startAt: '#' })).toEqual({ startAt: '#' });
    expect(parseGridSearch({ startAt: 'AB' })).toEqual({});
    expect(parseGridSearch({ startAt: 'M', sort: 'year' })).toEqual({ sort: 'year' });
  });

  it('verwirft den Sprung beim Wechsel der Sortierung und behält die Filter', () => {
    const search = parseGridSearch({ genre: 'Drama', startAt: 'K' });
    expect(updateGridSearch(search, { sort: 'addedAt' })).toEqual({ genre: 'Drama', sort: 'addedAt' });
    expect(updateGridSearch(search, { genre: undefined })).toEqual({ startAt: 'K' });
    expect(updateGridSearch(search, { watched: true })).toEqual({ genre: 'Drama', startAt: 'K', watched: true });
  });

  it('springt per A–Z zur Sortierung nach Titel, Richtung und Filter bleiben', () => {
    expect(jumpTo({ sort: 'year', desc: true, genre: 'Drama' }, 'D')).toEqual({ desc: true, genre: 'Drama', startAt: 'D' });
    expect(jumpTo({}, '#')).toEqual({ startAt: '#' });
  });

  it('Facetten ohne Sortierung, Richtung und Sprung', () => {
    expect(facetQuery({ sort: 'year', desc: true, startAt: 'A', genre: 'Drama', watched: false })).toEqual({ genre: 'Drama', watched: false });
  });

  it('A–Z-Leiste: # zuerst, dann A bis Z, Zahlen aus den Facetten', () => {
    expect(letters).toHaveLength(27);
    expect(letters[0]).toBe('#');
    expect(letters.at(-1)).toBe('Z');
    const counts = letterCounts({ total: 3, genres: [], years: [], tags: [], collections: [], letters: [{ value: 'A', count: '2' }, { value: '#', count: 1 }] });
    expect(counts.get('A')).toBe(2);
    expect(counts.get('#')).toBe(1);
    expect(counts.get('B')).toBeUndefined();
  });

  it('Art der obersten Ebene je Bibliothekstyp, Auflösung nicht bei Serien', () => {
    const types = libraryTypesByName();
    expect(topKind(types.get('movies'))).toBe('movie');
    expect(topKind(types.get('shows'))).toBe('show');
    // clips: its only kind is not listed; books: two listed top-level kinds; an unknown type: none.
    expect([topKind(types.get('clips')), topKind(types.get('books')), topKind(undefined)]).toEqual([undefined, undefined, undefined]);
    expect(showsResolutionFilter('show')).toBe(false);
    expect(showsResolutionFilter('movie')).toBe(true);
  });
});

describe('Tastatur', () => {
  it('bewegt im Raster um eine Spalte bzw. Zeile und bleibt in den Grenzen', () => {
    expect(gridTarget('ArrowRight', 1, 4, 10)).toBe(2);
    expect(gridTarget('ArrowDown', 2, 4, 10)).toBe(6);
    expect(gridTarget('ArrowUp', 6, 4, 10)).toBe(2);
    expect(gridTarget('ArrowUp', 2, 4, 10)).toBeNull();
    expect(gridTarget('ArrowDown', 8, 4, 10)).toBeNull();
    expect(gridTarget('ArrowLeft', 1, 4, 10)).toBeNull();
    expect(gridTarget('End', 3, 4, 10)).toBe(10);
    expect(gridTarget('Home', 3, 4, 10)).toBe(1);
    expect(gridTarget('Enter', 3, 4, 10)).toBeNull();
  });

  it('bewegt in einer Reihe nur waagerecht', () => {
    expect(rowTarget('ArrowRight', 0, 3)).toBe(1);
    expect(rowTarget('ArrowRight', 2, 3)).toBeNull();
    expect(rowTarget('ArrowLeft', 0, 3)).toBeNull();
    expect(rowTarget('End', 0, 3)).toBe(2);
    expect(rowTarget('ArrowDown', 0, 3)).toBeNull();
  });
});
