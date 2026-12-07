// Kept free of Playwright so Vitest can test it (D144). All times are epoch ms of the one clock that the browser
// and the test process share inside the Playwright runner.

export interface MediaEvent {
  readonly type: string;
  readonly wall: number;
  readonly currentTime: number;
}

export interface MediaSample {
  readonly wall: number;
  readonly currentTime: number;
  readonly shownAt: number;
}

export type WriteOrigin = 'hls' | 'engine' | 'unknown';

/** One write of `currentTime` (the engine's correction, hls.js start position or its hole nudge of +1 us). */
export interface CurrentTimeWrite {
  readonly wall: number;
  readonly from: number;
  readonly to: number;
  readonly origin: WriteOrigin;
  /** Top app stack frames as `path:line:col`, outside the recorder. */
  readonly frames: readonly string[];
}

export interface Recording {
  readonly events: readonly MediaEvent[];
  readonly writes: readonly CurrentTimeWrite[];
  readonly samples: readonly MediaSample[];
  /** Every call of the recorder's interval, also when it takes no media sample. */
  readonly ticks: readonly number[];
}

export interface Boundary {
  /** Program end on the server clock (epoch ms), compared with `shownAt`. */
  readonly at: number;
  readonly from: string;
  readonly to: string;
}

export interface JudgmentInput {
  readonly recording: Recording;
  readonly boundaries: readonly Boundary[];
  /** Ticks of the test process's own clock. */
  readonly clock: readonly number[];
}

export interface Check {
  readonly name: string;
  readonly interval: readonly [number, number];
  readonly ok: boolean;
  readonly message: string;
}

export interface Freeze {
  readonly from: number;
  readonly to: number;
  readonly pageGapMs: number;
  readonly clockGapMs: number;
  /** End of the recovery span that still counts as part of the freeze. */
  readonly recoveredAt: number;
}

export type Verdict = 'pass' | 'fail' | 'environment-freeze';

export interface Judgment {
  readonly checks: readonly Check[];
  readonly freezes: readonly Freeze[];
  readonly verdict: Verdict;
  readonly summary: string;
}

/** A seek that moves the picture; hls.js flushes the video pipeline at a video hole with a 1 us seek. */
export const correctionMinSeconds = 0.01;
/** Both recorders tick every 100 ms; a pause ten times as long is no scheduling jitter. */
export const freezeGapMs = 1000;
/** Run 1 (CI 2026-12-06) needed 16 s after the freeze until segments flowed again. */
export const freezeRecoveryMaxMs = 30_000;
/** Recovery and boundary checks want `currentTime` to keep up with the wall clock to this share. */
export const minProgressRate = 0.9;
/** Recovery is judged over this much wall time of samples. */
export const recoveryWindowMs = 2000;
/** Boundary checks compare samples this far before and behind the boundary (shown time). */
export const boundaryMarginMs = 2000;
/** A `waiting` up to this long after the start correction's `seeked` belongs to it. */
export const correctionSettleMs = 1000;
/** Shown progress may exceed wall progress by this much before it counts as a skipped segment. */
export const shownSlackSeconds = 1;

/** `hls` when the first app frame is hls.js (production chunk `assets/hls-*.js`, dev `.vite/deps/hls...`). */
export function writeOrigin(frames: readonly string[]): WriteOrigin {
  const first = frames.at(0);
  if (first === undefined) return 'unknown';
  // Vite flattens the dependency id `hls.js` to `hls__js.js`, so the dev path is matched by its folder.
  return first.includes('/hls-') || first.includes('hls.js') || first.includes('/.vite/deps/hls') ? 'hls' : 'engine';
}

const iso = (wall: number) => new Date(wall).toISOString();

function gaps(ticks: readonly number[]): [number, number][] {
  const found: [number, number][] = [];
  for (let i = 1; i < ticks.length; i++) if (ticks[i] - ticks[i - 1] > freezeGapMs) found.push([ticks[i - 1], ticks[i]]);
  return found;
}

function recoveryEnd(samples: readonly MediaSample[], freezeEnd: number): number {
  const latest = freezeEnd + freezeRecoveryMaxMs;
  for (const [i, start] of samples.entries()) {
    if (start.wall < freezeEnd) continue;
    const end = samples.slice(i + 1).find((s) => s.wall >= start.wall + recoveryWindowMs);
    if (end === undefined || end.wall > latest) break;
    if (end.currentTime - start.currentTime >= minProgressRate * ((end.wall - start.wall) / 1000)) return end.wall;
  }
  return latest;
}

/** A host freeze: a page gap and a test-process clock gap at the same time; a page-only gap is our own code. */
export function hostFreezes(recording: Recording, clock: readonly number[]): Freeze[] {
  const clockGaps = gaps(clock);
  const freezes: Freeze[] = [];
  for (const [pageFrom, pageTo] of gaps(recording.ticks)) {
    for (const [clockFrom, clockTo] of clockGaps) {
      const from = Math.max(pageFrom, clockFrom);
      const to = Math.min(pageTo, clockTo);
      if (from >= to) continue;
      freezes.push({ from, to, pageGapMs: pageTo - pageFrom, clockGapMs: clockTo - clockFrom, recoveredAt: recoveryEnd(recording.samples, to) });
    }
  }
  return freezes;
}

const describeWrite = (w: CurrentTimeWrite) =>
  `${iso(w.wall)}: ${w.from.toFixed(3)} -> ${w.to.toFixed(3)} (origin ${w.origin}${w.frames.length > 0 ? `, ${w.frames.join(' < ')}` : ''})`;

interface BoundaryRate {
  readonly label: string;
  readonly rate: number;
}

function boundaryChecks(samples: readonly MediaSample[], boundaries: readonly Boundary[]): { checks: Check[]; rates: BoundaryRate[] } {
  const checks: Check[] = [];
  const rates: BoundaryRate[] = [];
  for (const [i, boundary] of boundaries.entries()) {
    const number = String(i + 1);
    const before = samples.filter((s) => s.shownAt <= boundary.at - boundaryMarginMs).at(-1);
    const behind = samples.find((s) => s.shownAt >= boundary.at + boundaryMarginMs);
    if (before === undefined || behind === undefined) throw new Error(`no samples around boundary ${number}`);
    const wall = (behind.wall - before.wall) / 1000;
    const progress = behind.currentTime - before.currentTime;
    const shown = (behind.shownAt - before.shownAt) / 1000;
    const across = `boundary ${number} (${boundary.from} > ${boundary.to}, ${wall.toFixed(1)} s wall)`;
    const interval = [before.wall, behind.wall] as const;
    const progressOk = progress >= minProgressRate * wall;
    checks.push({
      name: `currentTime over boundary ${number}`,
      interval,
      ok: progressOk,
      message: `currentTime over ${across}: ${progress.toFixed(3)} s${progressOk ? '' : `, expected >= ${(minProgressRate * wall).toFixed(3)} s`}`,
    });
    // A skipped segment (a hole in the playlist) shows as a jump forward of the program date-time on screen.
    const shownOk = shown <= wall + shownSlackSeconds;
    checks.push({
      name: `shown time over boundary ${number}`,
      interval,
      ok: shownOk,
      message: `shown time over ${across}: ${shown.toFixed(3)} s${shownOk ? '' : `, expected <= ${(wall + shownSlackSeconds).toFixed(3)} s`}`,
    });
    rates.push({ label: `boundary ${number}`, rate: wall > 0 ? progress / wall : 0 });
  }
  return { checks, rates };
}

export function judgeBoundaries(input: JudgmentInput, options: { readonly ci: boolean }): Judgment {
  const { events, writes, samples } = input.recording;
  const firstPlaying = events.find((e) => e.type === 'playing');
  if (firstPlaying === undefined) throw new Error('no playing event');
  const after = events.filter((e) => e.wall >= firstPlaying.wall);
  const corrections = writes.filter((w) => w.wall >= firstPlaying.wall && Math.abs(w.to - w.from) > correctionMinSeconds);
  const checks: Check[] = [];

  const correctionList = corrections.map(describeWrite).join(', ');
  const start = corrections.at(0);
  if (corrections.length <= 1) {
    checks.push({
      name: 'at most one correction seek',
      interval: [start?.wall ?? firstPlaying.wall, start?.wall ?? firstPlaying.wall],
      ok: true,
      message: `at most one correction seek (${correctionList})`,
    });
  }
  for (const [i, extra] of corrections.slice(1).entries()) {
    checks.push({
      name: `correction seek ${String(i + 2)}`,
      interval: [extra.wall, extra.wall],
      ok: false,
      message: `at most one correction seek: seek ${String(i + 2)} at ${describeWrite(extra)}; all: ${correctionList}`,
    });
  }

  const seekStart = start?.wall;
  const seekEnd = seekStart === undefined ? undefined : after.find((e) => e.type === 'seeked' && e.wall >= seekStart)?.wall;
  const corrected = (wall: number) => seekStart !== undefined && wall >= seekStart && (seekEnd === undefined || wall <= seekEnd + correctionSettleMs);
  const stalls = after.filter((e) => e.type === 'waiting' && !corrected(e.wall));
  if (stalls.length === 0) checks.push({ name: 'waiting events after the first frame', interval: [firstPlaying.wall, firstPlaying.wall], ok: true, message: 'waiting events after the first frame: none' });
  for (const stall of stalls) {
    checks.push({ name: 'waiting event after the first frame', interval: [stall.wall, stall.wall], ok: false, message: `waiting events after the first frame: ${iso(stall.wall)}` });
  }

  const boundary = boundaryChecks(samples, input.boundaries);
  checks.push(...boundary.checks);

  const freezes = hostFreezes(input.recording, input.clock);
  const failing = checks.filter((c) => !c.ok);
  const inside = (c: Check) => freezes.some((f) => c.interval[0] <= f.recoveredAt && c.interval[1] >= f.from);
  const verdict: Verdict = failing.length === 0 ? 'pass' : options.ci && failing.every(inside) ? 'environment-freeze' : 'fail';
  const rates = boundary.rates.map((r) => `${r.label} ${r.rate.toFixed(2)}`).join(', ');
  const freezeText = freezes.length === 0 ? 'none' : freezes.map(describeFreeze).join(', ');
  return { checks, freezes, verdict, summary: `${rates}; freezes ${freezeText}; verdict ${verdict}` };
}

export function describeFreeze(f: Freeze): string {
  return `${iso(f.from)}..${iso(f.to)} (page gap ${String(f.pageGapMs)} ms, clock gap ${String(f.clockGapMs)} ms, recovered ${iso(f.recoveredAt)})`;
}
