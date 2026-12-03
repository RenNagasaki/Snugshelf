import { describe, expect, it } from 'vitest';
import { axisTicks, formatTime, halfHourFloor, isAiring, maxGuideHours, minutesInto, placement, shiftWindow, windowMinutes, windowOf } from './time';

const at = (iso: string) => Date.parse(iso);
const iso = (ms: number) => new Date(ms).toISOString();

describe('halfHourFloor', () => {
  it('floors to the local half hour including seconds and milliseconds', () => {
    expect(halfHourFloor('2026-06-01T10:29:59.999Z', 'UTC').toISOString()).toBe('2026-06-01T10:00:00.000Z');
    expect(halfHourFloor('2026-06-01T10:30:00.000Z', 'UTC').toISOString()).toBe('2026-06-01T10:30:00.000Z');
    expect(halfHourFloor('2026-06-01T10:44:10.500Z', 'Europe/Berlin').toISOString()).toBe('2026-06-01T10:30:00.000Z');
  });

  it('floors on the local clock of a zone with a 45-minute offset', () => {
    // Kathmandu is UTC+05:45: 10:20 UTC is 16:05 local, the local half hour began at 16:00 = 10:15 UTC.
    expect(halfHourFloor('2026-06-01T10:20:00Z', 'Asia/Kathmandu').toISOString()).toBe('2026-06-01T10:15:00.000Z');
  });

  it('keeps both 02:00 half hours apart on the Berlin daylight-saving end', () => {
    expect(halfHourFloor('2026-10-25T00:40:00Z', 'Europe/Berlin').toISOString()).toBe('2026-10-25T00:30:00.000Z');
    expect(halfHourFloor('2026-10-25T01:10:00Z', 'Europe/Berlin').toISOString()).toBe('2026-10-25T01:00:00.000Z');
  });
});

describe('window', () => {
  it('spans the hours from its start and pages by moving both ends', () => {
    const range = windowOf('2026-06-01T10:00:00Z', 6);
    expect([iso(range.from), iso(range.to)]).toEqual(['2026-06-01T10:00:00.000Z', '2026-06-01T16:00:00.000Z']);
    expect(windowMinutes(range)).toBe(360);
    const later = shiftWindow(range, 3);
    expect([iso(later.from), iso(later.to)]).toEqual(['2026-06-01T13:00:00.000Z', '2026-06-01T19:00:00.000Z']);
    const earlier = shiftWindow(range, -3);
    expect([iso(earlier.from), iso(earlier.to)]).toEqual(['2026-06-01T07:00:00.000Z', '2026-06-01T13:00:00.000Z']);
  });

  it('never asks for more than 24 hours and never for a negative span', () => {
    expect(maxGuideHours).toBe(24);
    expect(windowMinutes(windowOf('2026-06-01T10:00:00Z', 24))).toBe(1440);
    expect(windowMinutes(windowOf('2026-06-01T10:00:00Z', 25))).toBe(1440);
    expect(windowMinutes(windowOf('2026-06-01T10:00:00Z', -1))).toBe(0);
  });
});

describe('placement', () => {
  const range = windowOf('2026-06-01T10:00:00Z', 6);

  it('places 10:15 to 11:45 in a 10:00 window at minute 15 with a span of 90', () => {
    expect(placement({ startsAt: '2026-06-01T10:15:00Z', endsAt: '2026-06-01T11:45:00Z' }, range)).toEqual({ start: 15, span: 90 });
  });

  it('clips a program at the start and at the end of the window', () => {
    expect(placement({ startsAt: '2026-06-01T09:00:00Z', endsAt: '2026-06-01T10:30:00Z' }, range)).toEqual({ start: 0, span: 30 });
    expect(placement({ startsAt: '2026-06-01T15:30:00Z', endsAt: '2026-06-01T17:00:00Z' }, range)).toEqual({ start: 330, span: 30 });
    expect(placement({ startsAt: '2026-06-01T08:00:00Z', endsAt: '2026-06-01T18:00:00Z' }, range)).toEqual({ start: 0, span: 360 });
  });

  it('leaves out programs that only touch or miss the window', () => {
    expect(placement({ startsAt: '2026-06-01T09:00:00Z', endsAt: '2026-06-01T10:00:00Z' }, range)).toBeNull();
    expect(placement({ startsAt: '2026-06-01T16:00:00Z', endsAt: '2026-06-01T17:00:00Z' }, range)).toBeNull();
  });

  it('places by UTC across the daylight-saving end', () => {
    const night = windowOf('2026-10-24T23:30:00Z', 6);
    // 02:30 CEST (00:30 UTC) to 02:30 CET (01:30 UTC) is one hour although both read 02:30.
    expect(placement({ startsAt: '2026-10-25T00:30:00Z', endsAt: '2026-10-25T01:30:00Z' }, night)).toEqual({ start: 60, span: 60 });
  });
});

describe('axis and clock', () => {
  it('shows 02:00 twice on the Berlin daylight-saving end of 2026-10-25', () => {
    const range = windowOf(halfHourFloor('2026-10-24T23:40:00Z', 'Europe/Berlin'), 6);
    expect(axisTicks(range).map((tick) => formatTime(tick, 'de', 'Europe/Berlin'))).toEqual([
      '01:30', '02:00', '02:30', '02:00', '02:30', '03:00', '03:30', '04:00', '04:30', '05:00', '05:30', '06:00',
    ]);
  });

  it('puts the now line by minutes from the window start, none outside', () => {
    const range = windowOf('2026-06-01T10:00:00Z', 6);
    expect(minutesInto('2026-06-01T10:07:30Z', range)).toBe(7.5);
    expect(minutesInto('2026-06-01T09:59:59Z', range)).toBeNull();
    expect(minutesInto('2026-06-01T16:00:01Z', range)).toBeNull();
  });

  it('counts a program as airing from its start up to, not including, its end', () => {
    const program = { startsAt: '2026-06-01T10:00:00Z', endsAt: '2026-06-01T10:30:00Z' };
    expect(isAiring(program, at('2026-06-01T09:59:59.999Z'))).toBe(false);
    expect(isAiring(program, at('2026-06-01T10:00:00Z'))).toBe(true);
    expect(isAiring(program, at('2026-06-01T10:30:00Z'))).toBe(false);
  });

  it('formats in the UI language and the given zone', () => {
    expect(formatTime('2026-06-01T10:15:00Z', 'de', 'Europe/Berlin')).toBe('12:15');
    expect(formatTime('2026-06-01T22:15:00Z', 'en', 'UTC')).toBe('10:15 PM');
  });
});
