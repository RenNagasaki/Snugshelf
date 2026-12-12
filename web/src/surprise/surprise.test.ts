import { describe, expect, it } from 'vitest';
import { readSurpriseFilters, surpriseContext, surpriseQuery, writeSurpriseFilters } from './surprise';

function memoryStorage(initial: Record<string, string> = {}) {
  const data = new Map(Object.entries(initial));
  return {
    data,
    getItem: (k: string) => data.get(k) ?? null,
    setItem: (k: string, v: string) => {
      data.set(k, v);
    },
  };
}

describe('surprise filters in storage', () => {
  it('keeps one entry per person and place', () => {
    const storage = memoryStorage();
    writeSurpriseFilters('u1', surpriseContext(undefined), { genre: 'Drama', maxRuntime: 90 }, storage);
    writeSurpriseFilters('u1', surpriseContext('lib-a'), { unwatched: true }, storage);
    expect([...storage.data.keys()].sort()).toEqual(['snugshelf-surprise-u1-home', 'snugshelf-surprise-u1-library:lib-a']);
    expect(readSurpriseFilters('u1', 'home', storage)).toEqual({ genre: 'Drama', maxRuntime: 90 });
    expect(readSurpriseFilters('u1', 'library:lib-a', storage)).toEqual({ unwatched: true });
    expect(readSurpriseFilters('u2', 'home', storage)).toEqual({});
  });

  it('drops values outside the options and unreadable entries', () => {
    const storage = memoryStorage({
      'snugshelf-surprise-u1-home': JSON.stringify({
        libraryId: '', genre: 7, maxRuntime: 33, maxAgeRating: 18, unwatched: 'yes', minRating: 11, other: 1,
      }),
      'snugshelf-surprise-u1-library:x': '{not json',
      'snugshelf-surprise-u1-library:y': '[1]',
    });
    expect(readSurpriseFilters('u1', 'home', storage)).toEqual({ maxAgeRating: 18 });
    expect(readSurpriseFilters('u1', 'library:x', storage)).toEqual({});
    expect(readSurpriseFilters('u1', 'library:y', storage)).toEqual({});
  });

  it('a throwing storage reads as empty and writes nothing', () => {
    const broken = {
      getItem: () => {
        throw new Error('denied');
      },
      setItem: () => {
        throw new Error('full');
      },
    };
    expect(readSurpriseFilters('u1', 'home', broken)).toEqual({});
    expect(() => { writeSurpriseFilters('u1', 'home', { genre: 'Drama' }, broken); }).not.toThrow();
  });
});

describe('surprise query', () => {
  it('sends only set filters', () => {
    expect(surpriseQuery({}, undefined, [])).toEqual({});
    expect(surpriseQuery({ genre: 'Drama', maxRuntime: 60, maxAgeRating: 0, unwatched: true, minRating: 7 }, undefined, [])).toEqual({
      genre: 'Drama', maxRuntime: 60, maxAgeRating: 0, unwatched: true, minRating: 7,
    });
  });

  it('a fixed library wins, a remembered one only while it is selectable', () => {
    expect(surpriseQuery({ libraryId: 'a' }, 'b', ['a'])).toEqual({ libraryId: 'b' });
    expect(surpriseQuery({ libraryId: 'a' }, undefined, ['a', 'c'])).toEqual({ libraryId: 'a' });
    expect(surpriseQuery({ libraryId: 'gone' }, undefined, ['a'])).toEqual({});
  });
});
