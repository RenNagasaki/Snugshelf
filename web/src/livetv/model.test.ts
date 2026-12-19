import { describe, expect, it } from 'vitest';
import { ApiError } from '../api/problem';
import { errorAt, fieldOf } from './fieldErrors';
import { byNumber, isFillerOnly, parseClipTagsSearch, toInt } from './model';

describe('model helpers', () => {
  it('sorts channels by their numeric number, then by name', () => {
    const sorted = byNumber([
      { number: '10', name: 'Ten' },
      { number: 9, name: 'Nine' },
      { number: '9', name: 'Also nine' },
      { number: 100, name: 'Hundred' },
    ]);
    expect(sorted.map((c) => c.name)).toEqual(['Also nine', 'Nine', 'Ten', 'Hundred']);
  });

  it('coerces integer fields and keeps null', () => {
    expect(toInt('42')).toBe(42);
    expect(toInt(7)).toBe(7);
    expect(toInt(null)).toBeNull();
  });

  it('treats only an item-less fallback as filler', () => {
    expect(isFillerOnly({ itemId: null, role: 'fallback' })).toBe(true);
    expect(isFillerOnly({ itemId: 'i1', role: 'fallback' })).toBe(false);
    expect(isFillerOnly({ itemId: null, role: 'content' })).toBe(false);
  });

  it('keeps non-empty clip filters and turns a parsed number back into text', () => {
    expect(parseClipTagsSearch({ libraryId: 'lib-1', tag: 123, q: '', other: 'x' })).toEqual({ libraryId: 'lib-1', tag: '123' });
    expect(parseClipTagsSearch({ q: 'intro', tag: null, libraryId: ['a'] })).toEqual({ q: 'intro' });
  });
});

describe('field errors', () => {
  const invalid = new ApiError({ status: 400, code: 'schedule.invalid', extensions: { field: 'blocks[0].entries[1].count' } });

  it('reads the field path of a problem', () => {
    expect(fieldOf(invalid)).toBe('blocks[0].entries[1].count');
    expect(fieldOf(new ApiError({ status: 400, code: 'request.invalid', extensions: { field: '' } }))).toBeNull();
    expect(fieldOf(new ApiError({ status: 409, code: 'channel.number_taken' }))).toBeNull();
    expect(fieldOf(new Error('network'))).toBeNull();
  });

  it('hands the error only to the input with exactly that path', () => {
    expect(errorAt(invalid, 'blocks[0].entries[1].count')).toBe(invalid);
    expect(errorAt(invalid, 'blocks[0].entries[1]')).toBeNull();
    expect(errorAt(invalid, 'blocks[0].entries[10].count')).toBeNull();
  });
});
