// node --test tools/verify/ (verify.js, CI job license:check)
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { main, trimResults } from './e2e-artifacts.mjs';

const script = join(dirname(fileURLToPath(import.meta.url)), 'e2e-artifacts.mjs');

function withDir(files, fn) {
  const dir = mkdtempSync(join(tmpdir(), 'e2e-artifacts-'));
  try {
    for (const [rel, bytes] of Object.entries(files)) {
      mkdirSync(dirname(join(dir, rel)), { recursive: true });
      writeFileSync(join(dir, rel), Buffer.alloc(bytes, 0x61));
    }
    fn(dir);
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

function runMain(args) {
  let out = '';
  let err = '';
  const code = main(args, { out: (s) => { out += s; }, err: (s) => { err += s; } });
  return { code, lines: out.split('\n').filter((l) => l !== ''), err };
}

test('under budget nothing is deleted and no list is written', () => {
  withDir({ 'a/trace.zip': 300, 'a/junit.xml': 100 }, (dir) => {
    assert.deepEqual(trimResults(dir, 400), { totalBefore: 400, totalAfter: 400, dropped: [] });
    assert.equal(existsSync(join(dir, 'a/trace.zip')), true);
    assert.equal(existsSync(join(dir, 'dropped-traces.txt')), false);
  });
});

test('over budget the largest trace goes first and a smaller one stays once the budget holds', () => {
  withDir({ 'small/trace.zip': 200, 'big/trace.zip': 500, 'junit.xml': 100 }, (dir) => {
    assert.deepEqual(trimResults(dir, 600), {
      totalBefore: 800,
      totalAfter: 300,
      dropped: [{ path: 'big/trace.zip', bytes: 500 }],
    });
    assert.equal(existsSync(join(dir, 'big/trace.zip')), false);
    assert.equal(existsSync(join(dir, 'small/trace.zip')), true);
    assert.equal(readFileSync(join(dir, 'dropped-traces.txt'), 'utf8'), 'big/trace.zip\t500\n');
  });
});

test('two equal traces: the first by relative path goes', () => {
  withDir({ 'b-run/trace.zip': 400, 'a-run/trace.zip': 400 }, (dir) => {
    assert.deepEqual(trimResults(dir, 500), {
      totalBefore: 800,
      totalAfter: 400,
      dropped: [{ path: 'a-run/trace.zip', bytes: 400 }],
    });
    assert.equal(existsSync(join(dir, 'b-run/trace.zip')), true);
  });
});

test('several traces are dropped in order until the sum fits', () => {
  withDir({ 'x/trace.zip': 300, 'y/trace.zip': 200, 'z/trace.zip': 100, 'report.html': 50 }, (dir) => {
    const result = trimResults(dir, 160);
    assert.deepEqual(result.dropped, [{ path: 'x/trace.zip', bytes: 300 }, { path: 'y/trace.zip', bytes: 200 }]);
    assert.equal(result.totalAfter, 150);
    assert.equal(readFileSync(join(dir, 'dropped-traces.txt'), 'utf8'), 'x/trace.zip\t300\ny/trace.zip\t200\n');
  });
});

test('non-trace files over budget: nothing is deleted and the CLI reports it', () => {
  withDir({ 'a/video.webm': 700, 'a/attachments/recording-x.json': 300, 'a/trace.zip.bak': 100 }, (dir) => {
    const { code, lines } = runMain([dir, '500']);
    assert.equal(code, 0);
    assert.deepEqual(lines, [
      'e2e artifacts: 1100 -> 1100 bytes, dropped 0 traces',
      'e2e artifacts: files other than traces alone exceed the budget of 500 bytes, nothing left to drop',
    ]);
    assert.equal(existsSync(join(dir, 'a/video.webm')), true);
    assert.equal(existsSync(join(dir, 'a/attachments/recording-x.json')), true);
    assert.equal(existsSync(join(dir, 'a/trace.zip.bak')), true);
    assert.equal(existsSync(join(dir, 'dropped-traces.txt')), false);
  });
});

test('attachments json stays even when every trace is dropped and the sum is still over budget', () => {
  withDir({ 'a/trace.zip': 400, 'a/attachments/recording-x.json': 600 }, (dir) => {
    assert.deepEqual(trimResults(dir, 500), {
      totalBefore: 1000,
      totalAfter: 600,
      dropped: [{ path: 'a/trace.zip', bytes: 400 }],
    });
    assert.equal(readFileSync(join(dir, 'a/attachments/recording-x.json')).length, 600);
  });
});

test('empty and missing folders give zeros and exit 0', () => {
  withDir({}, (dir) => {
    assert.deepEqual(trimResults(dir, 10), { totalBefore: 0, totalAfter: 0, dropped: [] });
    const missing = join(dir, 'nope');
    assert.deepEqual(trimResults(missing, 10), { totalBefore: 0, totalAfter: 0, dropped: [] });
    const { code, lines } = runMain([missing, '10']);
    assert.equal(code, 0);
    assert.deepEqual(lines, ['e2e artifacts: 0 -> 0 bytes, dropped 0 traces']);
    assert.equal(existsSync(missing), false);
  });
});

test('usage errors exit 2', () => {
  assert.equal(runMain([]).code, 2);
  assert.equal(runMain(['dir']).code, 2);
  assert.equal(runMain(['dir', '-5']).code, 2);
  assert.equal(runMain(['dir', '40MB']).code, 2);
});

test('stdin invocation with --input-type=module takes the arguments after "-"', () => {
  withDir({ 'p/trace.zip': 900, 'q/trace.zip': 300, 'junit.xml': 100 }, (dir) => {
    const res = spawnSync(process.execPath, ['--input-type=module', '-', dir, '1000'], {
      input: readFileSync(script),
      encoding: 'utf8',
    });
    assert.equal(res.status, 0, res.stderr);
    assert.equal(res.stdout, 'e2e artifacts: 1300 -> 400 bytes, dropped 1 traces\n');
    assert.equal(existsSync(join(dir, 'p/trace.zip')), false);
    assert.equal(existsSync(join(dir, 'q/trace.zip')), true);
    assert.equal(readFileSync(join(dir, 'dropped-traces.txt'), 'utf8'), 'p/trace.zip\t900\n');
  });
});

test('the file run directly works as the main module', () => {
  withDir({ 't/trace.zip': 50 }, (dir) => {
    const res = spawnSync(process.execPath, [script, dir, '10'], { encoding: 'utf8' });
    assert.equal(res.status, 0, res.stderr);
    assert.equal(res.stdout, 'e2e artifacts: 50 -> 0 bytes, dropped 1 traces\n');
  });
});
