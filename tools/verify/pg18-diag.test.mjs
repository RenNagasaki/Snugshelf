// node --test tools/verify/ (verify.js, CI job license:check)
// Expected values are computed by hand from the fixtures in fixtures/pg18-diag/ (see the fixture notes below).
import assert from 'node:assert/strict';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import {
  analyze, counterDelta, cpuPercents, decileIndex, loadDir, main, median, p90, parseJunit, parseTsv, runWindow, slope,
} from './pg18-diag.mjs';

const fixtures = join(dirname(fileURLToPath(import.meta.url)), 'fixtures', 'pg18-diag');
const T0 = Date.parse('2026-12-02T10:00:00.000Z');

// linear: run window 10:00:00..10:10:00, so each decile is one minute.
//   sqlite host starts every 30 s, ms = 1000 + 100 per minute; postgres host starts at minute m + 15 s, ms = 2050 + 200 m
//   (= 2000 + 200 per minute); db-create postgres at m + 10 s, ms = 30 + 10 m; one sqlite host-stop at t1 with 500 ms.
//   load.tsv every 30 s with constant counter rates per 30 s: cpu 600/30/150/1950/150/30/30/60 (total 3000),
//   cgroup 45 s CPU, test ticks 3000 (clk 100). docker-host.tsv every 10 s with a 30 s gap at 10:04:50..10:05:20,
//   per 10 s cpu 2600/0/1000/3600/400/0/0/400 (total 8000), load1 6 on 8 cores.
const linear = analyze(loadDir(join(fixtures, 'linear')));
const sparse = analyze(loadDir(join(fixtures, 'sparse')));

function close(actual, expected, message) {
  assert.ok(actual !== null && Math.abs(actual - expected) < 1e-9, `${message}: expected ${expected}, got ${actual}`);
}

test('median and p90 follow the binding definitions', () => {
  assert.equal(median([3, 1, 2]), 2);
  assert.equal(median([4, 1, 3, 2]), 2.5);
  assert.equal(median([null, 5]), 5);
  assert.equal(median([]), null);
  assert.equal(p90([1, 2, 3, 4, 5, 6, 7, 8, 9, 10]), 9);
  assert.equal(p90([11, 2, 3, 4, 5, 6, 7, 8, 9, 10, 1]), 10);
  assert.equal(p90([7]), 7);
  assert.equal(p90([]), null);
});

test('deciles split the window evenly and the last one includes t1', () => {
  const w = { t0: 0, t1: 1000 };
  assert.equal(decileIndex(w, 0), 0);
  assert.equal(decileIndex(w, 99), 0);
  assert.equal(decileIndex(w, 100), 1);
  assert.equal(decileIndex(w, 999), 9);
  assert.equal(decileIndex(w, 1000), 9);
  assert.equal(decileIndex(w, 1001), null);
  assert.equal(decileIndex(w, -1), null);
  assert.equal(decileIndex({ t0: 5, t1: 5 }, 5), 0);
});

test('counter delta uses the last sample before the decile, the first decile its own first sample', () => {
  const w = { t0: 0, t1: 1000 };
  const s = [{ t: 0, c: 10 }, { t: 50, c: 15 }, { t: 90, c: 20 }, { t: 150, c: null }, { t: 180, c: 40 }];
  assert.deepEqual(counterDelta(w, s, 0, ['c']), { dtMs: 90, c: 10 });
  assert.deepEqual(counterDelta(w, s, 1, ['c']), { dtMs: 90, c: 20 });
  assert.equal(counterDelta(w, s, 2, ['c']), null);
});

test('cpu percentages from known counter differences', () => {
  const p = cpuPercents({ cpu_user: 500, cpu_nice: 0, cpu_system: 100, cpu_idle: 300, cpu_iowait: 50, cpu_irq: 0, cpu_softirq: 0, cpu_steal: 50 });
  close(p.busy, 65, 'busy');
  close(p.steal, 5, 'steal');
  close(p.iowait, 5, 'iowait');
  assert.deepEqual(cpuPercents(null), { busy: null, steal: null, iowait: null });
});

test('slope is the least-squares fit', () => {
  close(slope([{ x: 0, y: 1 }, { x: 1, y: 3 }, { x: 2, y: 5 }]), 2, 'slope');
  close(slope([{ x: 0, y: 0 }, { x: 1, y: 2 }, { x: 2, y: 1 }]), 0.5, 'slope');
  assert.equal(slope([{ x: 1, y: 1 }]), null);
  assert.equal(slope([{ x: 1, y: 1 }, { x: 1, y: 2 }]), null);
});

test('parseJunit reads classname, name and time and decodes entities', () => {
  const cases = parseJunit(
    '<testsuite><testcase classname="A.B" name="A.B.C(s: &quot;x&amp;y&quot;)" time="1.250" />' +
    "<testcase name='A.B.D' classname='A.B' time=''><failure/></testcase></testsuite>",
  );
  assert.deepEqual(cases, [
    { classname: 'A.B', name: 'A.B.C(s: "x&y")', time: 1.25 },
    { classname: 'A.B', name: 'A.B.D', time: null },
  ]);
});

test('parseTsv keeps text columns, turns empty and invalid numbers into null and drops rows without a time', () => {
  const rows = parseTsv('utc\tevent\tms\theap_mb\r\n\r\n2026-12-02T10:00:00.000Z\thost-start\t12\t\r\nbad\thost-start\t1\t2\r\n2026-12-02T10:00:01.000Z\tx\tabc\r\n');
  assert.equal(rows.length, 2);
  assert.equal(rows[0].event, 'host-start');
  assert.equal(rows[0].ms, 12);
  assert.equal(rows[0].heap_mb, null);
  assert.equal(rows[0].t, T0);
  assert.equal(rows[1].ms, null);
  assert.equal(rows[1].heap_mb, null);
});

test('linear: run window and test count', () => {
  assert.deepEqual(runWindow(loadDir(join(fixtures, 'linear')).timings), { t0: T0, t1: T0 + 600000 });
  assert.equal(linear.tests, 30);
  assert.deepEqual(linear.timingFiles, ['timings-100.tsv', 'timings-200.tsv']);
});

test('linear: host start deciles have the hand-computed medians and p90', () => {
  // Decile i holds sqlite 1000+100i and 1050+100i and postgres 2050+200i.
  for (let i = 0; i < 10; i++) {
    const d = linear.timing[i];
    assert.equal(d.hostStarts, 3, `starts ${i}`);
    assert.equal(d.ms.median, 1050 + 100 * i, `ms median ${i}`);
    assert.equal(d.ms.p90, 2050 + 200 * i, `ms p90 ${i}`);
    assert.equal(d.startupMs.median, 750 + 100 * i, `startup median ${i}`);
    assert.equal(d.startupMs.p90, 1750 + 200 * i, `startup p90 ${i}`);
    assert.equal(d.buildMs.median, 100);
    assert.equal(d.startMs.median, 200);
    assert.equal(d.dbCreateMs.postgres, 30 + 10 * i, `db-create ${i}`);
    assert.equal(d.dbCreateMs.sqlite, null);
    assert.equal(d.maxPoolPending, i);
  }
  assert.equal(linear.timing[0].hostStopMs, null);
  assert.equal(linear.timing[9].hostStopMs, 500);
});

test('linear: template, process maxima and per-process gc differences', () => {
  const [d0, d1, , , , , , , , d9] = linear.timing;
  assert.equal(d0.templateCount, 2);
  assert.equal(d0.templateMs, 1150);
  assert.equal(d1.templateCount, 0);
  assert.equal(d0.maxLiveHosts, 1);
  assert.equal(d9.maxLiveHosts, 4);
  assert.equal(d0.maxThreads, 41);
  assert.equal(d9.maxThreads, 60);
  assert.equal(d0.maxHeapMb, 105);
  assert.equal(d9.maxHeapMb, 200);
  // sqlite gc_gen2 = record index (1 in decile 0, 2 per decile, 3 in decile 9 with the stop), postgres 1 then 3.
  assert.deepEqual(linear.timing.map((d) => d.gcGen2), [2, 5, 5, 5, 5, 5, 5, 5, 5, 6]);
  assert.deepEqual(linear.timing.map((d) => d.gcPauseMs), [10, 25, 25, 25, 25, 25, 25, 25, 25, 30]);
});

test('linear: load deciles from constant counter rates', () => {
  for (const d of linear.load) {
    close(d.busyPct, 30, `busy ${d.decile}`);
    close(d.stealPct, 2, `steal ${d.decile}`);
    close(d.iowaitPct, 5, `iowait ${d.decile}`);
    close(d.containerCores, 1.5, `container cores ${d.decile}`);
    close(d.testCores, 1, `test cores ${d.decile}`);
    assert.equal(d.meanLoad1, 4);
    assert.equal(d.maxPgConns, 5);
    assert.equal(d.meanPgActive, 3);
    assert.equal(d.maxDockerContainers, 2);
    assert.equal(d.maxTestRssMb, 500);
  }
  assert.equal(linear.load[0].samples, 2);
  assert.equal(linear.load[9].samples, 3);
  assert.equal(linear.load[0].maxPgDbs, 4);
  assert.equal(linear.load[9].maxPgDbs, 23);
  assert.equal(linear.load[9].maxTestThreads, 120);
  assert.equal(linear.load[0].meanPgWaiting, 0.5);
  close(linear.load[9].meanPgWaiting, 1 / 3, 'pg waiting 9');
});

test('linear: --clk-tck scales the test process cores', () => {
  const result = analyze(loadDir(join(fixtures, 'linear')), { clkTck: 250 });
  close(result.load[4].testCores, 0.4, 'test cores at 250 ticks');
});

test('linear: docker host deciles and the known 30 s gap', () => {
  const host = linear.dockerHost;
  for (const d of host.deciles) {
    close(d.busyPct, 50, `busy ${d.decile}`);
    close(d.stealPct, 5, `steal ${d.decile}`);
    close(d.iowaitPct, 5, `iowait ${d.decile}`);
    assert.equal(d.meanLoad1, 6);
    assert.equal(d.meanLoad1PerCore, 0.75);
  }
  assert.deepEqual(host.deciles.map((d) => d.samples), [6, 6, 6, 6, 6, 4, 6, 6, 6, 7]);
  assert.deepEqual(host.longestGap, { gapMs: 30000, from: '2026-12-02T10:04:50Z', to: '2026-12-02T10:05:20Z' });
});

test('linear: exact slope and first/last decile ratio per kind', () => {
  close(linear.growth.sqlite.msPerMinute, 100, 'sqlite slope');
  close(linear.growth.postgres.msPerMinute, 200, 'postgres slope');
  assert.equal(linear.growth.sqlite.starts, 20);
  assert.equal(linear.growth.sqlite.firstMedian, 1025);
  assert.equal(linear.growth.sqlite.lastMedian, 1925);
  assert.equal(linear.growth.sqlite.ratio, 1925 / 1025);
  assert.equal(linear.growth.postgres.firstMedian, 2050);
  assert.equal(linear.growth.postgres.lastMedian, 3850);
  assert.equal(linear.growth.postgres.ratio, 3850 / 2050);
});

test('linear: JUnit class sums, join count and median test time per decile', () => {
  const j = linear.junit;
  assert.equal(j.testcases, 32);
  assert.equal(j.classes, 3);
  assert.equal(j.joined, 30);
  assert.deepEqual(j.topClasses.map((c) => [c.classname, c.count]), [
    ['Snugshelf.IntegrationTests.Beta.PgTests', 10],
    ['Snugshelf.IntegrationTests.Alpha.SqliteTests', 20],
    ['Snugshelf.Core.Tests.Gamma', 2],
  ]);
  close(j.topClasses[0].sum, 30.5, 'Beta sum');
  close(j.topClasses[1].sum, 29.5, 'Alpha sum');
  close(j.topClasses[2].sum, 1, 'Gamma sum');
  j.medianTimePerDecile.forEach((m, i) => close(m, 1.05 + 0.1 * i, `median test time ${i}`));
});

test('sparse: empty fields, an unknown event, a short line and a missing load.tsv never crash', () => {
  // Window 10:00:00..10:04:00 (24 s deciles): starts at 0 s (d0), 60 s (d2), 120 s (d5); stop with ms at 240 s (d9).
  assert.equal(sparse.window.t1 - sparse.window.t0, 240000);
  assert.equal(sparse.tests, 3);
  assert.equal(sparse.load, null);
  assert.equal(sparse.dockerHost, null);
  assert.equal(sparse.junit, null);
  assert.deepEqual(sparse.timing.map((d) => d.hostStarts), [1, 0, 1, 0, 0, 1, 0, 0, 0, 0]);
  assert.equal(sparse.timing[0].ms.median, 1000);
  assert.equal(sparse.timing[2].ms.median, null);
  assert.equal(sparse.timing[2].buildMs.median, 120);
  assert.equal(sparse.timing[2].startupMs.median, null);
  assert.equal(sparse.timing[5].ms.median, 3000);
  assert.equal(sparse.timing[7].dbCreateMs.postgres, null);
  assert.equal(sparse.timing[8].hostStopMs, null);
  assert.equal(sparse.timing[9].hostStopMs, 400);
  assert.equal(sparse.timing[9].maxLiveHosts, 0);
  assert.equal(sparse.timing[9].gcGen2, null);
  assert.equal(sparse.growth.sqlite.starts, 1);
  assert.equal(sparse.growth.sqlite.msPerMinute, null);
  assert.equal(sparse.growth.sqlite.ratio, null);
  assert.equal(sparse.growth.postgres.starts, 0);
});

test('main prints the report sections with the computed values', () => {
  let out = '';
  const code = main([join(fixtures, 'linear')], { out: (s) => { out += s; }, err: () => {} });
  assert.equal(code, 0);
  assert.match(out, /sqlite: 20 starts, slope 100 ms per minute, median first decile 1025 ms, last decile 1925 ms/);
  assert.match(out, /longest gap between samples: 30 s \(2026-12-02T10:04:50Z \.\. 2026-12-02T10:05:20Z\)/);
  assert.match(out, /32 testcases in 3 classes, 30 joined to host-start records/);
  assert.match(out, /\n {2}9 {2}3 {6}4 {4}30\.0 {8}2 {9}5 {7}1\.50 {11}1 {7}120 /);
  let sparseOut = '';
  assert.equal(main([join(fixtures, 'sparse')], { out: (s) => { sparseOut += s; }, err: () => {} }), 0);
  assert.match(sparseOut, /no load\.tsv/);
  assert.match(sparseOut, /no docker-host\.tsv/);
  assert.match(sparseOut, /no junit\/\*\.xml/);
});

test('main exits 2 without timing records or with bad arguments', () => {
  const empty = mkdtempSync(join(tmpdir(), 'pg18-diag-'));
  try {
    let err = '';
    assert.equal(main([empty], { out: () => {}, err: (s) => { err += s; } }), 2);
    assert.match(err, /no timing records/);
    assert.equal(main([], { out: () => {}, err: () => {} }), 2);
    assert.equal(main([empty, '--clk-tck', '0'], { out: () => {}, err: () => {} }), 2);
  } finally {
    rmSync(empty, { recursive: true, force: true });
  }
});
