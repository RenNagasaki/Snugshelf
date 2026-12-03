/** Local times of the area: formatting in the UI language and the guide window math (positions from UTC only). */

const minuteMs = 60_000;
const hourMs = 60 * minuteMs;

/** Width of the guide window, the step of "Earlier"/"Later" and the API limit of one `GET /guide`. */
export const guideHours = 6;
export const guidePageHours = 3;
export const maxGuideHours = 24;

type Instant = string | number | Date;

const toMs = (at: Instant) => (at instanceof Date ? at.getTime() : typeof at === 'number' ? at : Date.parse(at));

const zoneOption = (timeZone: string | undefined) => (timeZone === undefined ? {} : { timeZone });

/** Clock time (hours and minutes) in the UI language, in `timeZone` or the browser's zone. */
export function formatTime(at: Instant, language: string, timeZone?: string): string {
  return new Intl.DateTimeFormat(language, { hour: '2-digit', minute: '2-digit', ...zoneOption(timeZone) }).format(toMs(at));
}

/** Weekday, day and month with the clock time, for details and the window label. */
export function formatDayTime(at: Instant, language: string, timeZone?: string): string {
  return new Intl.DateTimeFormat(language, {
    weekday: 'short',
    day: 'numeric',
    month: 'short',
    hour: '2-digit',
    minute: '2-digit',
    ...zoneOption(timeZone),
  }).format(toMs(at));
}

/** Start of the local half hour that contains `now`; zones with 45-minute offsets floor on their own clock too. */
export function halfHourFloor(now: Instant, timeZone?: string): Date {
  const ms = toMs(now);
  const parts = new Intl.DateTimeFormat('en-US', { minute: 'numeric', second: 'numeric', hourCycle: 'h23', ...zoneOption(timeZone) }).formatToParts(ms);
  const part = (type: Intl.DateTimeFormatPartTypes) => Number(parts.find((p) => p.type === type)?.value ?? 0);
  const intoHalfHour = ((part('minute') % 30) * 60 + part('second')) * 1000 + (((ms % 1000) + 1000) % 1000);
  return new Date(ms - intoHalfHour);
}

export interface GuideWindow {
  /** UTC milliseconds. */
  readonly from: number;
  readonly to: number;
}

/** Window of `hours` from `from`, never longer than one `GET /guide` may ask for. */
export function windowOf(from: Instant, hours: number): GuideWindow {
  const start = toMs(from);
  return { from: start, to: start + Math.min(Math.max(hours, 0), maxGuideHours) * hourMs };
}

/** The same window moved by `hours` (negative = earlier). */
export function shiftWindow(window: GuideWindow, hours: number): GuideWindow {
  return { from: window.from + hours * hourMs, to: window.to + hours * hourMs };
}

export function windowMinutes(window: GuideWindow): number {
  return (window.to - window.from) / minuteMs;
}

/** Start and span in minutes from the window start, clipped at both edges; `null` outside the window. */
export function placement(program: { readonly startsAt: string; readonly endsAt: string }, window: GuideWindow): { start: number; span: number } | null {
  const start = Math.max(Date.parse(program.startsAt), window.from);
  const end = Math.min(Date.parse(program.endsAt), window.to);
  if (!(end > start)) return null;
  return { start: (start - window.from) / minuteMs, span: (end - start) / minuteMs };
}

/** Minutes from the window start to `at`, `null` outside the window (the now line). */
export function minutesInto(at: Instant, window: GuideWindow): number | null {
  const ms = toMs(at);
  return ms < window.from || ms > window.to ? null : (ms - window.from) / minuteMs;
}

/** Axis marks every `stepMinutes` in UTC; their labels repeat a local time when daylight saving ends. */
export function axisTicks(window: GuideWindow, stepMinutes = 30): number[] {
  const ticks: number[] = [];
  for (let at = window.from; at < window.to; at += stepMinutes * minuteMs) ticks.push(at);
  return ticks;
}

/** Whether the program runs at `now` (start inclusive, end exclusive). */
export function isAiring(program: { readonly startsAt: string; readonly endsAt: string }, now: number): boolean {
  return Date.parse(program.startsAt) <= now && now < Date.parse(program.endsAt);
}
