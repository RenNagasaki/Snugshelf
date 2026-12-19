import { describe, expect, it } from 'vitest';
import { formatBitRate, formatBytes, formatCalendarDay, formatGigabytes, formatPercent, niceMax, ticksPerSecond, watchedPercent, yearsBetween } from './format';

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

describe('formatBytes und formatBitRate', () => {
  it('wählen die Einheit dezimal, unter 10 mit einer Nachkommastelle', () => {
    expect(formatBytes(0, 'en')).toBe('0 B');
    expect(formatBytes(999, 'en')).toBe('999 B');
    expect(formatBytes(1_260_000_000, 'de')).toBe('1,3 GB');
    expect(formatBytes(1_500, 'en')).toBe('1.5 kB');
    expect(formatBytes(612_000_000, 'en')).toBe('612 MB');
    expect(formatBytes(8_000_000_000_000_000, 'en')).toBe('8,000 TB');
    expect(formatBitRate(125_000, 'en')).toBe('1 Mbit/s');
    expect(formatBitRate(2_500_000, 'en')).toBe('20 Mbit/s');
    expect(formatBitRate(100, 'en')).toBe('800 bit/s');
    expect(formatBitRate(-5, 'en')).toBe('0 bit/s');
  });

  it('formatPercent rechnet von Prozent', () => {
    expect(formatPercent(12.34, 'en')).toBe('12.3%');
    expect(formatPercent('100', 'en')).toBe('100%');
  });
});

describe('niceMax', () => {
  it('nimmt die nächste Stufe 1, 2, 5 × 10ⁿ ab dem Wert', () => {
    expect(niceMax(3_000_000, 125_000)).toBe(5_000_000);
    expect(niceMax(1_000, 1)).toBe(1_000);
    expect(niceMax(1_001, 1)).toBe(2_000);
    expect(niceMax(0.3, 0)).toBe(0.5);
  });

  it('hält die Untergrenze und fällt ohne Wert auf 1', () => {
    expect(niceMax(10, 125_000)).toBe(200_000);
    expect(niceMax(0, 0)).toBe(1);
  });
});

describe('Kalendertage (D127)', () => {
  it('formats a birthday without shifting it by the time zone', () => {
    expect(formatCalendarDay('1964-09-02', 'en-US')).toBe('September 2, 1964');
    expect(formatCalendarDay('1964-01-01', 'de-DE')).toBe('1. Januar 1964');
  });

  it('counts full years, the birthday itself included', () => {
    expect(yearsBetween('1964-09-02', '2026-09-01')).toBe(61);
    expect(yearsBetween('1964-09-02', '2026-09-02')).toBe(62);
    expect(yearsBetween('1964-09-02', '2026-11-28')).toBe(62);
    expect(yearsBetween('2000-02-29', '2001-02-28')).toBe(0);
    expect(yearsBetween('bad', '2026-01-01')).toBe(0);
  });
});
