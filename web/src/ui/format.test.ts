import { describe, expect, it } from 'vitest';
import { formatGigabytes, ticksPerSecond, watchedPercent } from './format';

describe('formatGigabytes', () => {
  it('rechnet dezimal und rundet auf eine Nachkommastelle', () => {
    expect(formatGigabytes(1_500_000_000, 'en')).toBe('1.5 GB');
    expect(formatGigabytes('42000000000', 'en')).toBe('42 GB');
    expect(formatGigabytes(1_260_000_000, 'de').replace(/\s/u, ' ')).toBe('1,3 GB');
  });

  it('null Bytes ergeben 0 GB', () => {
    expect(formatGigabytes(0, 'en')).toBe('0 GB');
  });
});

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
