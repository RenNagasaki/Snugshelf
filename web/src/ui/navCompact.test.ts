import { describe, expect, it } from 'vitest';
import { initialNavFit, nextNavFit, type NavFit } from './navCompact';

describe('nextNavFit', () => {
  it('stays expanded while the pill fits, also exactly at the edge', () => {
    expect(nextNavFit(initialNavFit, 0, 1440)).toBe(initialNavFit);
  });

  it('collapses one pixel past the room and remembers the header width the expanded pill needs', () => {
    expect(nextNavFit(initialNavFit, 1, 1100)).toEqual({ level: 'compact', expandAt: 1101, unstackAt: null });
  });

  it('expands again only once the header reaches that width, the narrower compact pill does not count', () => {
    const compact: NavFit = { level: 'compact', expandAt: 1101, unstackAt: null };
    expect(nextNavFit(compact, -200, 1100)).toBe(compact);
    expect(nextNavFit(compact, -200, 1101)).toEqual(initialNavFit);
  });

  it('stacks when even the compact pill overflows and keeps the expand width for later', () => {
    const compact: NavFit = { level: 'compact', expandAt: 1101, unstackAt: null };
    expect(nextNavFit(compact, 80, 900)).toEqual({ level: 'stacked', expandAt: 1101, unstackAt: 980 });
  });

  it('stacked ignores the overflow of its own full-width row and returns to compact at the remembered width', () => {
    const stacked: NavFit = { level: 'stacked', expandAt: 1101, unstackAt: 980 };
    expect(nextNavFit(stacked, 500, 979)).toBe(stacked);
    expect(nextNavFit(stacked, -600, 980)).toEqual({ level: 'compact', expandAt: 1101, unstackAt: null });
  });

  it('a jump from stacked straight to a wide window goes through compact and then expands', () => {
    const stacked: NavFit = { level: 'stacked', expandAt: 1101, unstackAt: 980 };
    const compact = nextNavFit(stacked, 0, 1440);
    expect(compact.level).toBe('compact');
    expect(nextNavFit(compact, -300, 1440)).toEqual(initialNavFit);
  });
});
