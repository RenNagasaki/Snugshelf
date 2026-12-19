import { describe, expect, it } from 'vitest';
import { parseAdminContentSearch, sortBy } from './adminContentSearch';

describe('admin content search', () => {
  it('keeps only valid values and drops the defaults', () => {
    expect(parseAdminContentSearch({ library: 'l1', q: 'matrix', unmatched: '1', sort: 'catalogueId', desc: 'true', page: '3' })).toEqual({
      library: 'l1', q: 'matrix', unmatched: true, sort: 'catalogueId', desc: true, page: 3,
    });
    expect(parseAdminContentSearch({ library: '', q: '  ', unmatched: 'no', sort: 'title', desc: false, page: 1 })).toEqual({});
    expect(parseAdminContentSearch({ sort: 'rating', page: '2.5' })).toEqual({});
    expect(parseAdminContentSearch({ page: 0 })).toEqual({});
    expect(parseAdminContentSearch({ unmatched: true, page: 2 })).toEqual({ unmatched: true, page: 2 });
  });

  it('flips the direction on the active column, starts ascending on another and resets the page', () => {
    expect(sortBy({ page: 4 }, 'title')).toEqual({ desc: true });
    expect(sortBy({ desc: true }, 'title')).toEqual({});
    expect(sortBy({ sort: 'year', desc: true, page: 2, library: 'l1' }, 'addedAt')).toEqual({ sort: 'addedAt', library: 'l1' });
    expect(sortBy({ sort: 'year' }, 'year')).toEqual({ sort: 'year', desc: true });
  });
});
