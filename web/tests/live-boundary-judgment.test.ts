// @vitest-environment node
import { describe, expect, it } from 'vitest';
import {
  judgeBoundaries,
  writeOrigin,
  type Boundary,
  type CurrentTimeWrite,
  type MediaEvent,
  type MediaSample,
} from '../e2e/liveBoundaryJudgment';

const base = Date.UTC(2026, 11, 6, 20, 0, 0);
const at = (ms: number) => base + ms;
/** Shown time = program date-time of `currentTime` 0 plus `currentTime`. */
const shownBase = Date.UTC(2026, 11, 6, 19, 59, 0);

interface Span {
  readonly until: number;
  /** `currentTime` seconds per wall second. */
  readonly rate: number;
  /** false: nothing shown, the page records no sample (its ticks go on). */
  readonly sampled?: boolean;
  /** Seconds `currentTime` jumps at the start of the span (segments arrived while nothing was shown). */
  readonly jump?: number;
}

interface Timeline {
  readonly spans: readonly Span[];
  readonly pageGaps?: readonly (readonly [number, number])[];
  readonly clockGaps?: readonly (readonly [number, number])[];
  readonly writes?: readonly CurrentTimeWrite[];
  readonly events?: readonly MediaEvent[];
  readonly boundaries?: readonly Boundary[];
}

const inside = (gaps: readonly (readonly [number, number])[], wall: number) => gaps.some(([from, to]) => wall > from && wall < to);

/** Ticks and samples every 100 ms from 0 to the last span's end, relative ms converted to epoch ms. */
function build(timeline: Timeline) {
  const pageGaps = timeline.pageGaps ?? [];
  const clockGaps = timeline.clockGaps ?? [];
  const samples: MediaSample[] = [];
  const ticks: number[] = [];
  const clock: number[] = [];
  let currentTime = 0;
  let wall = 0;
  for (const span of timeline.spans) {
    currentTime += span.jump ?? 0;
    for (; wall < span.until; wall += 100) {
      if (!inside(clockGaps, wall)) clock.push(at(wall));
      if (!inside(pageGaps, wall)) {
        ticks.push(at(wall));
        if (span.sampled ?? true) samples.push({ wall: at(wall), currentTime: Math.round(currentTime * 1e6) / 1e6, shownAt: shownBase + Math.round(currentTime * 1000) });
      }
      currentTime += span.rate / 10;
    }
  }
  const startCorrection: CurrentTimeWrite = { wall: at(600), from: 5.526, to: 7.887, origin: 'engine', frames: ['/assets/index-abc.js:1:100'] };
  const events: readonly MediaEvent[] = timeline.events ?? [
    { type: 'playing', wall: at(500), currentTime: 5.526 },
    { type: 'seeking', wall: at(600), currentTime: 7.887 },
    { type: 'waiting', wall: at(650), currentTime: 7.887 },
    { type: 'seeked', wall: at(700), currentTime: 7.887 },
  ];
  return {
    recording: { events, writes: [startCorrection, ...(timeline.writes ?? [])], samples, ticks },
    boundaries: timeline.boundaries ?? [],
    clock,
  };
}

/** Boundary at shown `currentTime` seconds. */
const boundary = (seconds: number, from: string, to: string): Boundary => ({ at: shownBase + seconds * 1000, from, to });

/**
 * Run 1 (CI 2026-12-06): a 22 s page gap overlapping a test-process clock gap, then nothing shown while segments are
 * missing; boundary 2 comes out at 13.64 s over 16.4 s wall.
 */
function runOne(options: { clockGap?: boolean; extraWrite?: CurrentTimeWrite } = {}) {
  return build({
    spans: [
      { until: 20_000, rate: 1 },
      { until: 42_000, rate: 0 },
      { until: 43_100, rate: 1 },
      { until: 59_400, rate: 0, sampled: false },
      { until: 120_000, rate: 1, jump: 13.64 - 0.1 },
    ],
    pageGaps: [[19_900, 42_000]],
    clockGaps: options.clockGap === false ? [] : [[21_000, 41_000]],
    writes: options.extraWrite === undefined ? [] : [options.extraWrite],
    boundaries: [boundary(10, 'Direct Probe', 'Remux Probe'), boundary(23, 'Remux Probe', 'Two Audio Probe'), boundary(80, 'Two Audio Probe', 'Direct Probe')],
  });
}

const allFine = () =>
  build({
    spans: [{ until: 100_000, rate: 1 }],
    boundaries: [boundary(30, 'Direct Probe', 'Remux Probe'), boundary(60, 'Remux Probe', 'Two Audio Probe'), boundary(90, 'Two Audio Probe', 'Direct Probe')],
  });

const failed = (judgment: ReturnType<typeof judgeBoundaries>) => judgment.checks.filter((c) => !c.ok).map((c) => c.message);

describe('judgeBoundaries', () => {
  it('passes a run without gaps where every check holds', () => {
    const judgment = judgeBoundaries(allFine(), { ci: true });
    expect(judgment.verdict).toBe('pass');
    expect(judgment.freezes).toEqual([]);
    expect(judgment.checks.map((c) => c.name)).toEqual([
      'at most one correction seek',
      'waiting events after the first frame',
      'currentTime over boundary 1',
      'shown time over boundary 1',
      'currentTime over boundary 2',
      'shown time over boundary 2',
      'currentTime over boundary 3',
      'shown time over boundary 3',
    ]);
    expect(judgment.summary).toBe('boundary 1 1.00, boundary 2 1.00, boundary 3 1.00; freezes none; verdict pass');
  });

  it('fails a boundary at 0.83 without gaps with the message of the old check', () => {
    const recording = build({
      spans: [
        { until: 40_000, rate: 1 },
        { until: 52_000, rate: 0.79 },
        { until: 60_000, rate: 1 },
      ],
      boundaries: [boundary(41, 'Remux Probe', 'Two Audio Probe')],
    });
    const judgment = judgeBoundaries(recording, { ci: true });
    expect(judgment.verdict).toBe('fail');
    expect(failed(judgment)).toEqual(['currentTime over boundary 1 (Remux Probe > Two Audio Probe, 4.8 s wall): 4.002 s, expected >= 4.320 s']);
    expect(judgment.summary).toBe('boundary 1 0.83; freezes none; verdict fail');
  });

  it('turns the run 1 shape into environment-freeze in CI and lists the freeze', () => {
    const judgment = judgeBoundaries(runOne(), { ci: true });
    expect(failed(judgment)).toEqual(['currentTime over boundary 2 (Remux Probe > Two Audio Probe, 16.4 s wall): 13.640 s, expected >= 14.760 s']);
    expect(judgment.freezes).toEqual([{ from: at(21_000), to: at(41_000), pageGapMs: 22_100, clockGapMs: 20_000, recoveredAt: at(61_400) }]);
    expect(judgment.verdict).toBe('environment-freeze');
    expect(judgment.summary).toBe(
      'boundary 1 1.00, boundary 2 0.83, boundary 3 1.00; freezes 2026-12-06T20:00:21.000Z..2026-12-06T20:00:41.000Z ' +
        '(page gap 22100 ms, clock gap 20000 ms, recovered 2026-12-06T20:01:01.400Z); verdict environment-freeze',
    );
  });

  it('fails the run 1 shape locally', () => {
    const judgment = judgeBoundaries(runOne(), { ci: false });
    expect(judgment.verdict).toBe('fail');
    expect(judgment.freezes).toHaveLength(1);
  });

  it('fails a page gap without a clock gap: our own code blocked the page', () => {
    const judgment = judgeBoundaries(runOne({ clockGap: false }), { ci: true });
    expect(judgment.freezes).toEqual([]);
    expect(judgment.verdict).toBe('fail');
  });

  it('sees no freeze when only media samples are missing while the page ticks on, even with a clock gap', () => {
    const recording = build({
      spans: [
        { until: 20_000, rate: 1 },
        { until: 35_000, rate: 0, sampled: false },
        { until: 60_000, rate: 1 },
      ],
      clockGaps: [[21_000, 33_000]],
      boundaries: [boundary(21, 'Direct Probe', 'Remux Probe')],
    });
    const judgment = judgeBoundaries(recording, { ci: true });
    expect(judgment.freezes).toEqual([]);
    expect(failed(judgment)).toEqual(['currentTime over boundary 1 (Direct Probe > Remux Probe, 19.0 s wall): 4.000 s, expected >= 17.100 s']);
    expect(judgment.verdict).toBe('fail');
  });

  it('ends the recovery once playback keeps up again, so a failure 5 s later is outside', () => {
    const recording = build({
      spans: [
        { until: 20_000, rate: 1 },
        { until: 24_000, rate: 0 },
        { until: 30_000, rate: 0 },
        { until: 100_000, rate: 0.95 },
      ],
      pageGaps: [[20_000, 24_000]],
      clockGaps: [[20_500, 23_500]],
      writes: [{ wall: at(37_000), from: 17, to: 20, origin: 'engine', frames: ['/assets/index-abc.js:1:200'] }],
    });
    const judgment = judgeBoundaries(recording, { ci: true });
    expect(judgment.freezes).toEqual([{ from: at(20_500), to: at(23_500), pageGapMs: 4000, clockGapMs: 3000, recoveredAt: at(31_900) }]);
    expect(judgment.verdict).toBe('fail');
  });

  it('fails the run 2 shape and names the second seek with its origin', () => {
    const recording = build({
      spans: [{ until: 100_000, rate: 1 }],
      writes: [{ wall: at(78_000), from: 83.528, to: 77.52, origin: 'hls', frames: ['/assets/hls-xyz.js:2:300', '/assets/hls-xyz.js:2:900'] }],
    });
    const judgment = judgeBoundaries(recording, { ci: true });
    expect(judgment.verdict).toBe('fail');
    expect(failed(judgment)).toEqual([
      'at most one correction seek: seek 2 at 2026-12-06T20:01:18.000Z: 83.528 -> 77.520 (origin hls, /assets/hls-xyz.js:2:300 < /assets/hls-xyz.js:2:900); ' +
        'all: 2026-12-06T20:00:00.600Z: 5.526 -> 7.887 (origin engine, /assets/index-abc.js:1:100), ' +
        '2026-12-06T20:01:18.000Z: 83.528 -> 77.520 (origin hls, /assets/hls-xyz.js:2:300 < /assets/hls-xyz.js:2:900)',
    ]);
  });

  it('fails when one failing check is inside a freeze and another outside', () => {
    const outside: CurrentTimeWrite = { wall: at(100_000), from: 99, to: 93, origin: 'hls', frames: [] };
    const judgment = judgeBoundaries(runOne({ extraWrite: outside }), { ci: true });
    expect(judgment.checks.filter((c) => !c.ok).map((c) => c.name)).toEqual(['correction seek 2', 'currentTime over boundary 2']);
    expect(judgment.verdict).toBe('fail');
  });

  it('caps the recovery at 30 s: a failure 31 s after the freeze is outside, 29 s after inside', () => {
    const flat = (writeAt: number) =>
      build({
        spans: [
          { until: 10_000, rate: 1 },
          { until: 90_000, rate: 0 },
        ],
        pageGaps: [[10_000, 15_000]],
        clockGaps: [[10_000, 15_000]],
        writes: [{ wall: at(writeAt), from: 10, to: 4, origin: 'unknown', frames: [] }],
      });
    const late = judgeBoundaries(flat(15_000 + 31_000), { ci: true });
    expect(late.freezes.map((f) => f.recoveredAt)).toEqual([at(45_000)]);
    expect(late.verdict).toBe('fail');
    expect(judgeBoundaries(flat(15_000 + 29_000), { ci: true }).verdict).toBe('environment-freeze');
  });

  it('never counts a nudge of 0.01 s or less', () => {
    const recording = allFine();
    const nudges: CurrentTimeWrite[] = [
      { wall: at(40_000), from: 40, to: 40.000001, origin: 'hls', frames: [] },
      { wall: at(50_000), from: 50, to: 50.01, origin: 'hls', frames: [] },
    ];
    const judgment = judgeBoundaries({ ...recording, recording: { ...recording.recording, writes: [...recording.recording.writes, ...nudges] } }, { ci: false });
    expect(judgment.verdict).toBe('pass');
  });

  it('fails a waiting event outside the start correction', () => {
    const recording = build({
      spans: [{ until: 30_000, rate: 1 }],
      events: [
        { type: 'playing', wall: at(500), currentTime: 5.526 },
        { type: 'seeking', wall: at(600), currentTime: 7.887 },
        { type: 'seeked', wall: at(700), currentTime: 7.887 },
        { type: 'waiting', wall: at(1600), currentTime: 8.8 },
        { type: 'waiting', wall: at(20_000), currentTime: 27 },
      ],
    });
    expect(failed(judgeBoundaries(recording, { ci: false }))).toEqual(['waiting events after the first frame: 2026-12-06T20:00:20.000Z']);
  });
});

describe('writeOrigin', () => {
  it('names hls.js by its production chunk and the dev server dependency, other app frames engine, none unknown', () => {
    expect(writeOrigin(['/snug/assets/hls-Dk3s.js:2:4512', '/snug/assets/index-a1.js:9:1'])).toBe('hls');
    expect(writeOrigin(['/node_modules/.vite/deps/hls__js.js?v=1:120:7'])).toBe('hls');
    expect(writeOrigin(['/node_modules/.vite/deps/react-dom.js?v=1:120:7'])).toBe('engine');
    expect(writeOrigin(['/snug/assets/index-a1.js:9:1', '/snug/assets/hls-Dk3s.js:2:4512'])).toBe('engine');
    expect(writeOrigin(['/src/livetv-player/liveHls.ts:80:5'])).toBe('engine');
    expect(writeOrigin([])).toBe('unknown');
  });
});
