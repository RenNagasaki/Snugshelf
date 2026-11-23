import { describe, expect, it } from 'vitest';
import { ticksPerSecond, watchedPercent } from './format';

describe('watchedPercent', () => {
  it('rundet auf ganze Prozent und begrenzt auf 0 bis 100', () => {
    expect(watchedPercent(60 * ticksPerSecond, 120)).toBe(50);
    expect(watchedPercent(String(1 * ticksPerSecond), '300')).toBe(0);
    expect(watchedPercent(500 * ticksPerSecond, 100)).toBe(100);
    expect(watchedPercent(-1, 100)).toBe(0);
  });

  it('ohne Laufzeit null', () => {
    expect(watchedPercent(ticksPerSecond, null)).toBeNull();
    expect(watchedPercent(ticksPerSecond, undefined)).toBeNull();
    expect(watchedPercent(ticksPerSecond, 0)).toBeNull();
  });
});
