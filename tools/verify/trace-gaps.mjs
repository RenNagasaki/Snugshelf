#!/usr/bin/env node
// Freeze report of a Playwright trace (plan 2026-12-04-e2e-webkit-stability, T2).
//   node tools/verify/trace-gaps.mjs <trace.zip|dir> [--gap-ms 2000]
// Prints the requests, screencast gaps, the last frame and action end, and actions that never ended.
import { execFileSync } from 'node:child_process';
import { existsSync, mkdtempSync, readdirSync, readFileSync, rmSync, statSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

export const DEFAULT_GAP_MS = 2000;

function parseLines(text) {
  const events = [];
  for (const line of text.split('\n')) {
    if (line.trim() === '') continue;
    try {
      events.push(JSON.parse(line));
    } catch {
      // A trace cut off by a killed worker ends with a partial line.
    }
  }
  return events;
}

/** Parses a `*.trace` text: wall clock offset, screencast frames, actions and the latest time seen. */
export function parseTrace(text) {
  const result = { wallOffset: null, frames: [], actions: [], times: [] };
  const open = new Map();
  for (const e of parseLines(text)) {
    switch (e.type) {
      case 'context-options':
        if (Number.isFinite(e.wallTime) && Number.isFinite(e.monotonicTime)) {
          result.wallOffset = e.wallTime - e.monotonicTime;
        }
        if (Number.isFinite(e.monotonicTime)) result.times.push(e.monotonicTime);
        break;
      case 'screencast-frame':
        if (Number.isFinite(e.timestamp)) result.frames.push({ t: e.timestamp, page: e.pageId ?? '' });
        break;
      case 'before': {
        const action = { name: actionName(e), start: e.startTime, end: null };
        open.set(e.callId, action);
        result.actions.push(action);
        if (Number.isFinite(e.startTime)) result.times.push(e.startTime);
        break;
      }
      case 'after': {
        const action = open.get(e.callId);
        if (action && Number.isFinite(e.endTime)) {
          action.end = e.endTime;
          open.delete(e.callId);
        }
        if (Number.isFinite(e.endTime)) result.times.push(e.endTime);
        break;
      }
      default:
        if (Number.isFinite(e.time)) result.times.push(e.time);
    }
  }
  return result;
}

function actionName(e) {
  if (e.apiName) return e.apiName;
  if (e.title) return e.title;
  return [e.class, e.method].filter(Boolean).join('.') || String(e.callId ?? '?');
}

/** Parses a `*.network` text into requests on the trace clock; `wallOffset` maps wall time when `_monotonicTime` is missing. */
export function parseNetwork(text, wallOffset = null) {
  const requests = [];
  for (const e of parseLines(text)) {
    if (e.type !== 'resource-snapshot' || !e.snapshot) continue;
    const s = e.snapshot;
    let t = Number.isFinite(s._monotonicTime) ? s._monotonicTime : null;
    if (t === null && wallOffset !== null) {
      const wall = Date.parse(s.startedDateTime);
      if (Number.isFinite(wall)) t = wall - wallOffset;
    }
    if (t === null) continue;
    const status = s.response && Number.isFinite(s.response.status) ? s.response.status : -1;
    const duration = Number.isFinite(s.time) && s.time >= 0 ? s.time : null;
    requests.push({ t, status, duration, url: urlPath(s.request?.url ?? '') });
  }
  return requests;
}

function urlPath(url) {
  try {
    const u = new URL(url);
    if (u.protocol === 'blob:') return `blob:${new URL(u.pathname).pathname}`;
    if (u.protocol === 'data:') return 'data:';
    return u.pathname + u.search;
  } catch {
    return url;
  }
}

function gapsOf(times, gapMs) {
  const gaps = [];
  for (let i = 1; i < times.length; i++) {
    if (times[i] - times[i - 1] > gapMs) gaps.push({ from: times[i - 1], to: times[i] });
  }
  return gaps;
}

/** Builds the report lines from parsed traces and requests. */
export function report({ traces, requests }, { gapMs = DEFAULT_GAP_MS } = {}) {
  const frames = traces.flatMap((t) => t.frames);
  const actions = traces.flatMap((t) => t.actions);
  const allTimes = [
    ...traces.flatMap((t) => t.times),
    ...frames.map((f) => f.t),
    ...requests.map((r) => r.t),
    ...requests.filter((r) => r.duration !== null).map((r) => r.t + r.duration),
  ];
  if (allTimes.length === 0) return ['trace-gaps: no events'];
  const origin = Math.min(...allTimes);
  const end = Math.max(...allTimes);
  const rel = (t) => `+${Math.round(t - origin)}`;
  const ms = (d) => Math.round(d);

  const timeline = [];
  for (const r of requests) {
    const status = r.status < 0 ? 'NO RESPONSE' : String(r.status);
    const duration = r.duration === null ? '-' : `${ms(r.duration)}ms`;
    timeline.push({ t: r.t, line: `${rel(r.t)} ${status} ${duration} ${r.url}` });
  }
  const pages = [...new Set(frames.map((f) => f.page))].sort();
  for (const page of pages) {
    const suffix = pages.length > 1 ? ` [${page}]` : '';
    const times = frames.filter((f) => f.page === page).map((f) => f.t).sort((a, b) => a - b);
    for (const g of gapsOf(times, gapMs)) {
      timeline.push({ t: g.from, line: `GAP ${rel(g.from)} .. ${rel(g.to)} (${ms(g.to - g.from)} ms)${suffix}` });
    }
    const last = times[times.length - 1];
    if (end - last > gapMs) {
      timeline.push({ t: last, line: `GAP ${rel(last)} .. ${rel(end)} (${ms(end - last)} ms, no frame until trace end)${suffix}` });
    }
  }
  timeline.sort((a, b) => a.t - b.t);

  const lines = [
    `trace-gaps: ${requests.length} requests, ${frames.length} frames, ${actions.length} actions, gap > ${gapMs} ms, trace end ${rel(end)}`,
    ...timeline.map((x) => x.line),
  ];
  lines.push(frames.length === 0 ? 'NO FRAMES' : `LAST FRAME ${rel(Math.max(...frames.map((f) => f.t)))}`);
  const ends = actions.filter((a) => a.end !== null).map((a) => a.end);
  lines.push(ends.length === 0 ? 'NO ACTION ENDED' : `LAST ACTION END ${rel(Math.max(...ends))}`);
  const unfinished = actions.filter((a) => a.end === null).sort((a, b) => a.start - b.start);
  for (const a of unfinished) lines.push(`UNFINISHED ${Number.isFinite(a.start) ? rel(a.start) : '?'} ${a.name}`);
  return lines;
}

/** Reads every `*.trace` and `*.network` of an unpacked trace directory. */
export function loadDir(dir) {
  const files = readdirSync(dir).sort();
  const traces = new Map();
  for (const f of files.filter((n) => n.endsWith('.trace'))) {
    traces.set(f.slice(0, -'.trace'.length), parseTrace(readFileSync(join(dir, f), 'utf8')));
  }
  const fallbackOffset = [...traces.values()].find((t) => t.wallOffset !== null)?.wallOffset ?? null;
  const requests = [];
  for (const f of files.filter((n) => n.endsWith('.network'))) {
    const own = traces.get(f.slice(0, -'.network'.length))?.wallOffset;
    requests.push(...parseNetwork(readFileSync(join(dir, f), 'utf8'), own ?? fallbackOffset));
  }
  return { traces: [...traces.values()], requests };
}

function withTraceDir(path, fn) {
  if (statSync(path).isDirectory()) return fn(path);
  const dir = mkdtempSync(join(tmpdir(), 'trace-gaps-'));
  try {
    execFileSync('unzip', ['-q', '-o', path, '-d', dir], { stdio: ['ignore', 'ignore', 'pipe'] });
    return fn(dir);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

export function main(args, { out = (s) => process.stdout.write(s), err = (s) => process.stderr.write(s) } = {}) {
  let path = null;
  let gapMs = DEFAULT_GAP_MS;
  for (let i = 0; i < args.length; i++) {
    if (args[i] === '--gap-ms') {
      gapMs = Number(args[++i]);
      if (!Number.isFinite(gapMs) || gapMs < 0) {
        err('trace-gaps: --gap-ms needs a number >= 0\n');
        return 2;
      }
    } else if (path === null) {
      path = args[i];
    } else {
      err(`trace-gaps: unexpected argument ${args[i]}\n`);
      return 2;
    }
  }
  if (!path) {
    err('usage: node tools/verify/trace-gaps.mjs <trace.zip|dir> [--gap-ms 2000]\n');
    return 2;
  }
  if (!existsSync(path)) {
    err(`trace-gaps: ${path} does not exist\n`);
    return 2;
  }
  try {
    const lines = withTraceDir(path, (dir) => report(loadDir(dir), { gapMs }));
    out(`${lines.join('\n')}\n`);
    return 0;
  } catch (e) {
    err(`trace-gaps: ${e.message}\n`);
    return 2;
  }
}

if (process.argv[1] && fileURLToPath(import.meta.url) === process.argv[1]) {
  process.exitCode = main(process.argv.slice(2));
}
