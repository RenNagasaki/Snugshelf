// node --test tools/verify/ (verify.js, CI job license:check)
// fixtures/trace-gaps/freeze: context at 1000 (trace clock), frames every 100 ms at 1100..2000 and 7000..7500, a log
// at 9600, goto 1050..1500, click from 7200 never ended, a cut-off last line; requests at 1200, 1300 (wall clock only)
// and 7300 (status -1).
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { loadDir, main, parseNetwork, parseTrace, report } from './trace-gaps.mjs';

const fixtures = join(dirname(fileURLToPath(import.meta.url)), 'fixtures', 'trace-gaps');
const freeze = join(fixtures, 'freeze');

function run(args) {
  let out = '';
  let err = '';
  const code = main(args, { out: (s) => { out += s; }, err: (s) => { err += s; } });
  return { code, lines: out.split('\n').filter((l) => l !== ''), err };
}

test('freeze fixture gives the exact timeline, last frame, last action end and the unfinished action', () => {
  const { code, lines } = run([freeze]);
  assert.equal(code, 0);
  assert.deepEqual(lines, [
    'trace-gaps: 3 requests, 16 frames, 2 actions, gap > 2000 ms, trace end +8600',
    '+200 200 3ms /api/v1/channels',
    '+300 200 12ms /api/v1/live/c1/seg/0.m4s?v=1',
    'GAP +1000 .. +6000 (5000 ms)',
    '+6300 NO RESPONSE - /api/v1/live/c1/seg/1.m4s',
    'GAP +6500 .. +8600 (2100 ms, no frame until trace end)',
    'LAST FRAME +6500',
    'LAST ACTION END +500',
    'UNFINISHED +6200 Locator.click',
  ]);
});

test('a hole equal to the threshold is not reported, one millisecond above it is', () => {
  const at5000 = run([freeze, '--gap-ms', '5000']).lines.filter((l) => l.startsWith('GAP'));
  assert.deepEqual(at5000, []);
  const at4999 = run([freeze, '--gap-ms', '4999']).lines.filter((l) => l.startsWith('GAP'));
  assert.deepEqual(at4999, ['GAP +1000 .. +6000 (5000 ms)']);
});

test('a trace without frames reports no frames and its last action end', () => {
  const { code, lines } = run([join(fixtures, 'no-frames')]);
  assert.equal(code, 0);
  assert.deepEqual(lines, [
    'trace-gaps: 0 requests, 0 frames, 1 actions, gap > 2000 ms, trace end +400',
    'NO FRAMES',
    'LAST ACTION END +400',
  ]);
});

test('an empty directory reports no events', () => {
  const empty = mkdtempSync(join(tmpdir(), 'trace-gaps-test-'));
  try {
    assert.deepEqual(run([empty]).lines, ['trace-gaps: no events']);
  } finally {
    rmSync(empty, { recursive: true, force: true });
  }
});

test('parseNetwork: a missing response is status -1, wall time maps through the offset, blob and query paths', () => {
  const text = [
    '{"type":"resource-snapshot","snapshot":{"startedDateTime":"2026-12-04T16:00:01.000Z","request":{"url":"http://127.0.0.1:5000/a/b?x=1"}}}',
    '{"type":"resource-snapshot","snapshot":{"_monotonicTime":42,"time":0.6,"request":{"url":"blob:http://127.0.0.1:5000/0c1d"},"response":{"status":0}}}',
    '{"type":"resource-snapshot","snapshot":{"startedDateTime":"not a date","request":{"url":"http://127.0.0.1:5000/dropped"}}}',
  ].join('\n');
  const offset = Date.parse('2026-12-04T16:00:00.000Z') - 100;
  assert.deepEqual(parseNetwork(text, offset), [
    { t: 1100, status: -1, duration: null, url: '/a/b?x=1' },
    { t: 42, status: 0, duration: 0.6, url: 'blob:/0c1d' },
  ]);
  assert.deepEqual(parseNetwork(text, null).map((r) => r.url), ['blob:/0c1d']);
});

test('parseTrace: action names prefer apiName, then title, then class.method; an after without before is ignored', () => {
  const text = [
    '{"type":"before","callId":"a","startTime":1,"apiName":"page.goto","class":"Frame","method":"goto"}',
    '{"type":"before","callId":"b","startTime":2,"title":"Expect toHaveAttribute","class":"Test","method":"step"}',
    '{"type":"before","callId":"c","startTime":3,"class":"Locator","method":"click"}',
    '{"type":"after","callId":"zz","endTime":4}',
    '{"type":"after","callId":"b","endTime":5}',
  ].join('\n');
  const parsed = parseTrace(text);
  assert.deepEqual(parsed.actions, [
    { name: 'page.goto', start: 1, end: null },
    { name: 'Expect toHaveAttribute', start: 2, end: 5 },
    { name: 'Locator.click', start: 3, end: null },
  ]);
  assert.equal(parsed.wallOffset, null);
});

test('frames of two pages give separate gaps tagged with the page', () => {
  const traces = [{
    wallOffset: null,
    times: [],
    actions: [],
    frames: [{ t: 0, page: 'p1' }, { t: 3000, page: 'p1' }, { t: 100, page: 'p2' }, { t: 3000, page: 'p2' }],
  }];
  const lines = report({ traces, requests: [] }, { gapMs: 2000 }).filter((l) => l.startsWith('GAP'));
  assert.deepEqual(lines, ['GAP +0 .. +3000 (3000 ms) [p1]', 'GAP +100 .. +3000 (2900 ms) [p2]']);
});

test('a zip trace is unpacked and gives the same report as the directory', (t) => {
  try {
    execFileSync('zip', ['-v'], { stdio: 'ignore' });
    execFileSync('unzip', ['-v'], { stdio: 'ignore' });
  } catch {
    t.skip('zip or unzip CLI not installed');
    return;
  }
  const dir = mkdtempSync(join(tmpdir(), 'trace-gaps-zip-'));
  try {
    const zip = join(dir, 'trace.zip');
    execFileSync('zip', ['-q', '-j', zip, join(freeze, '0-trace.trace'), join(freeze, '0-trace.network')]);
    assert.deepEqual(run([zip]).lines, run([freeze]).lines);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test('invalid arguments exit 2', () => {
  assert.equal(run([]).code, 2);
  assert.equal(run([freeze, '--gap-ms', 'x']).code, 2);
  assert.equal(run([freeze, 'extra']).code, 2);
  assert.equal(run([join(fixtures, 'missing')]).code, 2);
});

test('loadDir maps a network file without monotonic time through its own trace offset', () => {
  const { requests } = loadDir(freeze);
  assert.deepEqual(requests.map((r) => r.t), [1200, 1300, 7300]);
});
