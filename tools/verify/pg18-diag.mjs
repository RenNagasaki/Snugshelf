#!/usr/bin/env node
// Analysis of the test:server:pg18 diagnosis artifacts (plan 2026-12-02-pg18-diagnosis, "Record formats" and T3).
//   node tools/verify/pg18-diag.mjs <dir> [--clk-tck <n>]
// <dir> holds diag/timings-*.tsv (at least one), optionally diag/load.tsv, diag/docker-host.tsv and junit/*.xml.
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

export const DECILES = 10;
export const KINDS = ['sqlite', 'postgres'];
const CPU_FIELDS = ['cpu_user', 'cpu_nice', 'cpu_system', 'cpu_idle', 'cpu_iowait', 'cpu_irq', 'cpu_softirq', 'cpu_steal'];
const TEXT_FIELDS = new Set(['utc', 'event', 'test', 'kind']);

/** Parses a TSV text with one header line into objects; numeric columns become numbers, empty or invalid ones null. */
export function parseTsv(text, source = '') {
  const lines = text.split('\n').map((l) => l.replace(/\r$/, ''));
  const headerIndex = lines.findIndex((l) => l.trim() !== '');
  if (headerIndex < 0) return [];
  const header = lines[headerIndex].split('\t');
  const rows = [];
  for (const line of lines.slice(headerIndex + 1)) {
    if (line.trim() === '') continue;
    const cells = line.split('\t');
    const row = { source };
    header.forEach((name, i) => {
      const raw = cells[i] ?? '';
      row[name] = TEXT_FIELDS.has(name) ? raw : parseNumber(raw);
    });
    row.t = parseTime(row.utc);
    if (row.t !== null) rows.push(row);
  }
  return rows;
}

export function parseNumber(raw) {
  if (raw === undefined || raw === null || String(raw).trim() === '') return null;
  const value = Number(raw);
  return Number.isFinite(value) ? value : null;
}

export function parseTime(utc) {
  if (!utc) return null;
  const t = Date.parse(utc);
  return Number.isFinite(t) ? t : null;
}

function decodeXml(s) {
  return s
    .replace(/&#x([0-9a-fA-F]+);/g, (_, h) => String.fromCodePoint(parseInt(h, 16)))
    .replace(/&#(\d+);/g, (_, d) => String.fromCodePoint(Number(d)))
    .replace(/&quot;/g, '"')
    .replace(/&apos;/g, "'")
    .replace(/&lt;/g, '<')
    .replace(/&gt;/g, '>')
    .replace(/&amp;/g, '&');
}

/** Extracts the testcase elements (classname, name, time in seconds) of a JUnit XML text. */
export function parseJunit(xml) {
  const cases = [];
  for (const match of xml.matchAll(/<testcase\b([^>]*)>/g)) {
    const attrs = {};
    for (const a of match[1].matchAll(/([\w:.-]+)\s*=\s*(?:"([^"]*)"|'([^']*)')/g)) {
      attrs[a[1]] = decodeXml(a[2] ?? a[3]);
    }
    cases.push({ classname: attrs.classname ?? '', name: attrs.name ?? '', time: parseNumber(attrs.time) });
  }
  return cases;
}

function readIfExists(path) {
  return existsSync(path) ? readFileSync(path, 'utf8') : null;
}

/** Reads all inputs of an artifact directory; missing optional files give empty lists. */
export function loadDir(dir) {
  const diag = join(dir, 'diag');
  const timingFiles = existsSync(diag)
    ? readdirSync(diag).filter((f) => /^timings-.*\.tsv$/.test(f)).sort()
    : [];
  const timings = timingFiles.flatMap((f) => parseTsv(readFileSync(join(diag, f), 'utf8'), f));
  const loadText = readIfExists(join(diag, 'load.tsv'));
  const hostText = readIfExists(join(diag, 'docker-host.tsv'));
  const junitDir = join(dir, 'junit');
  const junitFiles = existsSync(junitDir) ? readdirSync(junitDir).filter((f) => f.endsWith('.xml')).sort() : [];
  const junit = junitFiles.flatMap((f) => parseJunit(readFileSync(join(junitDir, f), 'utf8')));
  return {
    timingFiles,
    timings: sortByTime(timings),
    load: loadText === null ? null : sortByTime(parseTsv(loadText, 'load.tsv')),
    dockerHost: hostText === null ? null : sortByTime(parseTsv(hostText, 'docker-host.tsv')),
    junit: junitFiles.length ? junit : null,
  };
}

function sortByTime(rows) {
  return rows.map((r, i) => ({ r, i })).sort((a, b) => a.r.t - b.r.t || a.i - b.i).map((x) => x.r);
}

export function median(values) {
  const v = values.filter((x) => x !== null && x !== undefined).sort((a, b) => a - b);
  if (!v.length) return null;
  const mid = Math.floor(v.length / 2);
  return v.length % 2 ? v[mid] : (v[mid - 1] + v[mid]) / 2;
}

export function p90(values) {
  const v = values.filter((x) => x !== null && x !== undefined).sort((a, b) => a - b);
  if (!v.length) return null;
  return v[Math.ceil(0.9 * v.length) - 1];
}

export function mean(values) {
  const v = values.filter((x) => x !== null && x !== undefined);
  return v.length ? v.reduce((s, x) => s + x, 0) / v.length : null;
}

export function max(values) {
  const v = values.filter((x) => x !== null && x !== undefined);
  return v.length ? Math.max(...v) : null;
}

/** Run window t0..t1 = first and last utc over all timing records. */
export function runWindow(timings) {
  if (!timings.length) return null;
  const times = timings.map((r) => r.t);
  return { t0: Math.min(...times), t1: Math.max(...times) };
}

export function decileStart(window, i) {
  return window.t0 + (i * (window.t1 - window.t0)) / DECILES;
}

/** Decile of a timestamp, or null outside the run window; the last decile includes t1. */
export function decileIndex(window, t) {
  if (t < window.t0 || t > window.t1) return null;
  if (window.t1 === window.t0) return 0;
  return Math.min(DECILES - 1, Math.floor(((t - window.t0) * DECILES) / (window.t1 - window.t0)));
}

function byDecile(window, rows) {
  const buckets = Array.from({ length: DECILES }, () => []);
  for (const r of rows) {
    const d = decileIndex(window, r.t);
    if (d !== null) buckets[d].push(r);
  }
  return buckets;
}

/**
 * Difference of cumulative counters for one decile: last sample inside it minus the last sample before it
 * (first decile, or nothing before: its first sample). Only samples with all `fields` present count.
 */
export function counterDelta(window, samples, decile, fields) {
  const eligible = samples.filter((s) => fields.every((f) => s[f] !== null && s[f] !== undefined));
  const inside = eligible.filter((s) => decileIndex(window, s.t) === decile);
  if (!inside.length) return null;
  const last = inside[inside.length - 1];
  const start = decileStart(window, decile);
  let base = null;
  if (decile > 0) {
    const before = eligible.filter((s) => s.t >= window.t0 && s.t < start);
    base = before.length ? before[before.length - 1] : null;
  }
  base ??= inside[0];
  if (base === last) return null;
  const diff = { dtMs: last.t - base.t };
  for (const f of fields) diff[f] = last[f] - base[f];
  return diff;
}

/** Node busy, steal and iowait percent from the eight cpu_* differences. */
export function cpuPercents(delta) {
  if (!delta) return { busy: null, steal: null, iowait: null };
  const total = CPU_FIELDS.reduce((s, f) => s + delta[f], 0);
  if (total <= 0) return { busy: null, steal: null, iowait: null };
  return {
    busy: 100 * (1 - (delta.cpu_idle + delta.cpu_iowait) / total),
    steal: (delta.cpu_steal / total) * 100,
    iowait: (delta.cpu_iowait / total) * 100,
  };
}

function sumPerSource(window, records, decile, field) {
  const sources = [...new Set(records.map((r) => r.source))];
  let total = null;
  for (const source of sources) {
    const delta = counterDelta(window, records.filter((r) => r.source === source), decile, [field]);
    if (delta) total = (total ?? 0) + delta[field];
  }
  return total;
}

/** Section (b): host start, stop, db-create and process values per decile of the timing records. */
export function timingDeciles(timings, window) {
  const buckets = byDecile(window, timings);
  return buckets.map((rows, i) => {
    const starts = rows.filter((r) => r.event === 'host-start');
    const pick = (list, f) => list.map((r) => r[f]);
    const dbCreate = {};
    for (const kind of KINDS) {
      dbCreate[kind] = median(pick(rows.filter((r) => r.event === 'db-create' && r.kind === kind), 'ms'));
    }
    const templates = rows.filter((r) => r.event === 'template-create');
    return {
      decile: i,
      hostStarts: starts.length,
      ms: { median: median(pick(starts, 'ms')), p90: p90(pick(starts, 'ms')) },
      startupMs: { median: median(pick(starts, 'startup_ms')), p90: p90(pick(starts, 'startup_ms')) },
      buildMs: { median: median(pick(starts, 'build_ms')), p90: p90(pick(starts, 'build_ms')) },
      startMs: { median: median(pick(starts, 'start_ms')), p90: p90(pick(starts, 'start_ms')) },
      hostStopMs: median(pick(rows.filter((r) => r.event === 'host-stop'), 'ms')),
      dbCreateMs: dbCreate,
      templateCount: templates.length,
      templateMs: median(pick(templates, 'ms')),
      maxLiveHosts: max(pick(rows, 'live_hosts')),
      maxThreads: max(pick(rows, 'threads')),
      maxHeapMb: max(pick(rows, 'heap_mb')),
      maxPoolThreads: max(pick(rows, 'pool_threads')),
      maxPoolPending: max(pick(rows, 'pool_pending')),
      gcGen2: sumPerSource(window, timings, i, 'gc_gen2'),
      gcPauseMs: sumPerSource(window, timings, i, 'gc_pause_ms'),
    };
  });
}

/** Section (c): load.tsv per decile of the run window. */
export function loadDeciles(load, window, clkTck = 100) {
  const buckets = byDecile(window, load);
  return buckets.map((rows, i) => {
    const cpu = cpuPercents(counterDelta(window, load, i, CPU_FIELDS));
    const cg = counterDelta(window, load, i, ['cgroup_usage_usec']);
    const ticks = counterDelta(window, load, i, ['test_cpu_ticks']);
    const pick = (f) => rows.map((r) => r[f]);
    return {
      decile: i,
      samples: rows.length,
      meanLoad1: mean(pick('load1')),
      busyPct: cpu.busy,
      stealPct: cpu.steal,
      iowaitPct: cpu.iowait,
      containerCores: cg && cg.dtMs > 0 ? cg.cgroup_usage_usec / (cg.dtMs * 1000) : null,
      testCores: ticks && ticks.dtMs > 0 ? ticks.test_cpu_ticks / clkTck / (ticks.dtMs / 1000) : null,
      maxTestThreads: max(pick('test_threads')),
      maxTestRssMb: max(pick('test_rss_mb')),
      maxPgDbs: max(pick('pg_dbs')),
      maxPgConns: max(pick('pg_conns')),
      meanPgActive: mean(pick('pg_active')),
      meanPgWaiting: mean(pick('pg_waiting')),
      maxDockerContainers: max(pick('docker_containers')),
    };
  });
}

/** Section (c2): docker-host.tsv per decile of the run window. */
export function dockerHostDeciles(samples, window) {
  const buckets = byDecile(window, samples);
  return buckets.map((rows, i) => {
    const cpu = cpuPercents(counterDelta(window, samples, i, CPU_FIELDS));
    const perCore = rows.filter((r) => r.load1 !== null && r.ncpu).map((r) => r.load1 / r.ncpu);
    return {
      decile: i,
      samples: rows.length,
      meanLoad1: mean(rows.map((r) => r.load1)),
      meanLoad1PerCore: mean(perCore),
      busyPct: cpu.busy,
      stealPct: cpu.steal,
      iowaitPct: cpu.iowait,
    };
  });
}

/** Longest gap between consecutive samples over the whole file. */
export function longestGap(samples) {
  let best = null;
  for (let i = 1; i < samples.length; i++) {
    const gapMs = samples[i].t - samples[i - 1].t;
    if (!best || gapMs > best.gapMs) best = { gapMs, from: samples[i - 1].utc, to: samples[i].utc };
  }
  return best;
}

/** Least-squares slope of y over x; null with fewer than two points or no spread in x. */
export function slope(points) {
  if (points.length < 2) return null;
  const mx = mean(points.map((p) => p.x));
  const my = mean(points.map((p) => p.y));
  let num = 0;
  let den = 0;
  for (const p of points) {
    num += (p.x - mx) * (p.y - my);
    den += (p.x - mx) ** 2;
  }
  return den === 0 ? null : num / den;
}

/** Section (d): host start ms per minute of run time and last/first decile median, per kind. */
export function growth(timings, window) {
  const result = {};
  for (const kind of KINDS) {
    const starts = timings.filter((r) => r.event === 'host-start' && r.kind === kind && r.ms !== null);
    const points = starts.map((r) => ({ x: (r.t - window.t0) / 60000, y: r.ms }));
    const buckets = byDecile(window, starts);
    const first = median(buckets[0].map((r) => r.ms));
    const last = median(buckets[DECILES - 1].map((r) => r.ms));
    result[kind] = {
      starts: starts.length,
      msPerMinute: slope(points),
      firstMedian: first,
      lastMedian: last,
      ratio: first && last !== null ? last / first : null,
    };
  }
  return result;
}

/** Section (e): JUnit classes and the median test time per decile of the test's first host start. */
export function junitStats(cases, timings, window) {
  const classes = new Map();
  for (const c of cases) {
    const entry = classes.get(c.classname) ?? { classname: c.classname, count: 0, sum: 0 };
    entry.count++;
    entry.sum += c.time ?? 0;
    classes.set(c.classname, entry);
  }
  const topClasses = [...classes.values()].sort((a, b) => b.sum - a.sum || a.classname.localeCompare(b.classname)).slice(0, 15);
  const firstStart = new Map();
  for (const r of timings) {
    if (r.event === 'host-start' && r.test && !firstStart.has(r.test)) firstStart.set(r.test, r);
  }
  const perDecile = Array.from({ length: DECILES }, () => []);
  let joined = 0;
  for (const c of cases) {
    const start = firstStart.get(c.name);
    if (!start) continue;
    joined++;
    const d = decileIndex(window, start.t);
    if (d !== null) perDecile[d].push(c.time);
  }
  return {
    testcases: cases.length,
    classes: classes.size,
    topClasses,
    joined,
    medianTimePerDecile: perDecile.map((times) => median(times)),
  };
}

/** All statistics of one artifact directory's data; null when there are no timing records. */
export function analyze(data, { clkTck = 100 } = {}) {
  const window = runWindow(data.timings);
  if (!window) return null;
  const tests = new Set(data.timings.map((r) => r.test).filter((t) => t));
  return {
    window,
    timingFiles: data.timingFiles,
    tests: tests.size,
    timing: timingDeciles(data.timings, window),
    load: data.load ? loadDeciles(data.load, window, clkTck) : null,
    dockerHost: data.dockerHost
      ? { deciles: dockerHostDeciles(data.dockerHost, window), longestGap: longestGap(data.dockerHost) }
      : null,
    growth: growth(data.timings, window),
    junit: data.junit ? junitStats(data.junit, data.timings, window) : null,
  };
}

function fmt(value, digits = 1) {
  if (value === null || value === undefined) return '-';
  return Number.isInteger(value) ? String(value) : value.toFixed(digits);
}

function table(headers, rows) {
  const cells = [headers, ...rows.map((r) => r.map((c) => String(c)))];
  const widths = headers.map((_, i) => Math.max(...cells.map((r) => r[i].length)));
  return cells.map((r) => r.map((c, i) => c.padStart(widths[i])).join('  ')).join('\n');
}

/** Plain-text report of an analyze() result. */
export function formatReport(result) {
  const out = [];
  const { window } = result;
  const durationS = (window.t1 - window.t0) / 1000;
  out.push('(a) Run window');
  out.push(`  ${new Date(window.t0).toISOString()} .. ${new Date(window.t1).toISOString()} (${fmt(durationS)} s, decile ${fmt(durationS / DECILES)} s)`);
  out.push(`  timing files: ${result.timingFiles.length}, tests with timing records: ${result.tests}` +
    (result.junit ? `, JUnit testcases: ${result.junit.testcases}` : ''));
  out.push('');
  out.push('(b) Timing records per decile (ms)');
  out.push(table(
    ['dec', 'starts', 'ms p50', 'ms p90', 'startup p50', 'startup p90', 'build p50', 'build p90', 'start p50', 'start p90',
      'stop p50', 'db pg p50', 'db sqlite p50', 'tmpl n', 'tmpl ms', 'live', 'threads', 'heap MB', 'pool', 'pending', 'gc2', 'gc ms'],
    result.timing.map((d) => [d.decile, d.hostStarts, fmt(d.ms.median), fmt(d.ms.p90), fmt(d.startupMs.median), fmt(d.startupMs.p90),
      fmt(d.buildMs.median), fmt(d.buildMs.p90), fmt(d.startMs.median), fmt(d.startMs.p90), fmt(d.hostStopMs),
      fmt(d.dbCreateMs.postgres), fmt(d.dbCreateMs.sqlite), d.templateCount, fmt(d.templateMs), fmt(d.maxLiveHosts),
      fmt(d.maxThreads), fmt(d.maxHeapMb), fmt(d.maxPoolThreads), fmt(d.maxPoolPending), fmt(d.gcGen2), fmt(d.gcPauseMs)]),
  ));
  out.push('');
  out.push('(c) Node and test process load per decile (load.tsv)');
  if (!result.load) {
    out.push('  no load.tsv');
  } else {
    out.push(table(
      ['dec', 'n', 'load1', 'busy %', 'steal %', 'iowait %', 'ctr cores', 'test cores', 'test thr', 'rss MB', 'pg dbs',
        'pg conns', 'pg active', 'pg wait', 'containers'],
      result.load.map((d) => [d.decile, d.samples, fmt(d.meanLoad1, 2), fmt(d.busyPct), fmt(d.stealPct), fmt(d.iowaitPct),
        fmt(d.containerCores, 2), fmt(d.testCores, 2), fmt(d.maxTestThreads), fmt(d.maxTestRssMb), fmt(d.maxPgDbs),
        fmt(d.maxPgConns), fmt(d.meanPgActive, 2), fmt(d.meanPgWaiting, 2), fmt(d.maxDockerContainers)]),
    ));
  }
  out.push('');
  out.push('(c2) Docker host per decile (docker-host.tsv)');
  if (!result.dockerHost) {
    out.push('  no docker-host.tsv');
  } else {
    out.push(table(
      ['dec', 'n', 'load1', 'load1/core', 'busy %', 'steal %', 'iowait %'],
      result.dockerHost.deciles.map((d) => [d.decile, d.samples, fmt(d.meanLoad1, 2), fmt(d.meanLoad1PerCore, 2),
        fmt(d.busyPct), fmt(d.stealPct), fmt(d.iowaitPct)]),
    ));
    const gap = result.dockerHost.longestGap;
    out.push(gap ? `  longest gap between samples: ${fmt(gap.gapMs / 1000)} s (${gap.from} .. ${gap.to})` : '  longest gap: -');
  }
  out.push('');
  out.push('(d) Host start growth');
  for (const kind of KINDS) {
    const g = result.growth[kind];
    out.push(`  ${kind}: ${g.starts} starts, slope ${fmt(g.msPerMinute)} ms per minute, median first decile ${fmt(g.firstMedian)} ms, ` +
      `last decile ${fmt(g.lastMedian)} ms, ratio ${fmt(g.ratio, 2)}`);
  }
  out.push('');
  out.push('(e) JUnit');
  if (!result.junit) {
    out.push('  no junit/*.xml');
  } else {
    const j = result.junit;
    out.push(`  ${j.testcases} testcases in ${j.classes} classes, ${j.joined} joined to host-start records`);
    out.push(table(['class', 'tests', 'sum s'], j.topClasses.map((c) => [c.classname, c.count, fmt(c.sum)])));
    out.push(`  median test time per decile (s): ${j.medianTimePerDecile.map((m) => fmt(m, 3)).join(' ')}`);
  }
  return out.join('\n') + '\n';
}

/** CLI entry: returns the exit code; 2 for usage errors or no timing records. */
export function main(args, { out = (s) => process.stdout.write(s), err = (s) => process.stderr.write(s) } = {}) {
  let dir = null;
  let clkTck = 100;
  for (let i = 0; i < args.length; i++) {
    if (args[i] === '--clk-tck') {
      clkTck = parseNumber(args[++i]);
      if (!clkTck || clkTck <= 0) {
        err('pg18-diag: --clk-tck needs a positive number\n');
        return 2;
      }
    } else if (dir === null) {
      dir = args[i];
    } else {
      err(`pg18-diag: unexpected argument ${args[i]}\n`);
      return 2;
    }
  }
  if (!dir) {
    err('usage: node tools/verify/pg18-diag.mjs <dir> [--clk-tck <n>]\n');
    return 2;
  }
  const result = analyze(loadDir(dir), { clkTck });
  if (!result) {
    err(`pg18-diag: no timing records in ${join(dir, 'diag')}\n`);
    return 2;
  }
  out(formatReport(result));
  return 0;
}

if (process.argv[1] && fileURLToPath(import.meta.url) === process.argv[1]) {
  process.exitCode = main(process.argv.slice(2));
}
