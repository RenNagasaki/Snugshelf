// node --test tools/verify/ (verify.js, CI job license:check)
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, writeFileSync, mkdirSync } from 'node:fs';
import { createRequire } from 'node:module';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { afterEach, beforeEach, test } from 'node:test';
import { run } from './backend-green.mjs';

const { treeFingerprint } = createRequire(import.meta.url)('./scope.js');

let repo;
let fp;
let dotenv;
const env = {
  CI_API_V4_URL: 'https://gitlab.example.org/api/v4',
  CI_PROJECT_ID: '42',
  CI_JOB_TOKEN: 'token',
  CI_PIPELINE_ID: '77',
  CI_PIPELINE_SOURCE: 'push',
  CI_COMMIT_SHA: 'abc123',
  CI_PIPELINE_URL: 'https://gitlab.example.org/p/-/pipelines/77',
};

beforeEach(() => {
  repo = mkdtempSync(join(tmpdir(), 'backend-green-'));
  const git = (...args) => execFileSync('git', args, { cwd: repo, stdio: 'ignore' });
  git('init', '-q', '-b', 'main');
  mkdirSync(join(repo, 'src'));
  writeFileSync(join(repo, 'src', 'A.cs'), 'class A {}');
  git('add', '-A');
  git('-c', 'user.email=t@example.org', '-c', 'user.name=t', 'commit', '-qm', 'init');
  fp = treeFingerprint(repo);
  dotenv = join(repo, 'backend.env');
});
afterEach(() => rmSync(repo, { recursive: true, force: true }));

/** A fake fetch answering from `answers` in order (a number = status, an Error = thrown) and recording each call. */
function fakeFetch(...answers) {
  const calls = [];
  const fn = async (url, init) => {
    calls.push({ url, method: init.method, token: init.headers['JOB-TOKEN'], body: init.body });
    const next = answers.shift();
    if (next instanceof Error) throw next;
    assert.ok(next !== undefined, `unexpected request ${init.method} ${url}`);
    return { status: next };
  };
  return { fn, calls };
}

async function call(command, args, fetchFake, extra = {}) {
  const lines = [];
  const code = await run(command, args, { env: { ...env, ...extra.env }, root: repo, fetch: fetchFake.fn, log: (l) => lines.push(l), sleep: async () => {}, fingerprint: extra.fingerprint });
  return { code, out: lines.join('\n') };
}

const recordUrl = () => `https://gitlab.example.org/api/v4/projects/42/packages/generic/backend-green/${fp}/green.txt`;
const readEnv = () => readFileSync(dotenv, 'utf8');

test('status: an existing record covers exactly this pipeline', async () => {
  const f = fakeFetch(200);
  const { code } = await call('status', [dotenv], f);
  assert.equal(code, 0);
  assert.equal(readEnv(), `BACKEND_FP=${fp}\nBACKEND_COVERED=covered:77\n`);
  assert.deepEqual(f.calls, [{ url: recordUrl(), method: 'GET', token: 'token', body: undefined }]);
});

test('status: no record, a server error or a network error mean a full run', async () => {
  for (const answer of [404, 500, new Error('ECONNRESET')]) {
    const { code, out } = await call('status', [dotenv], fakeFetch(answer));
    assert.equal(code, 0);
    assert.equal(readEnv(), `BACKEND_FP=${fp}\nBACKEND_COVERED=0\n`);
    if (answer !== 404) assert.match(out, /^WARNING/);
  }
});

test('status: tags and pipelines not started by a push run in full without asking', async () => {
  for (const extra of [{ CI_COMMIT_TAG: 'v1.0.0' }, { CI_PIPELINE_SOURCE: 'web' }, { CI_PIPELINE_SOURCE: 'schedule' }]) {
    const f = fakeFetch();
    assert.equal((await call('status', [dotenv], f, { env: extra })).code, 0);
    assert.equal(readEnv(), `BACKEND_FP=${fp}\nBACKEND_COVERED=0\n`);
    assert.deepEqual(f.calls, []);
  }
});

test('missing CI variables, a bad fingerprint or a wrong call exit 2 without a request', async () => {
  const f = fakeFetch();
  assert.equal((await call('status', [dotenv], f, { env: { CI_JOB_TOKEN: '' } })).code, 2);
  assert.equal((await call('mark', [], f, { fingerprint: 'not-hex' })).code, 2);
  assert.equal((await call('mark', [], f, { fingerprint: null })).code, 2);
  assert.equal((await call('status', [], f)).code, 2);
  assert.equal((await call('check', [], f)).code, 2);
  assert.deepEqual(f.calls, []);
});

test('mark: an existing record is left alone', async () => {
  const f = fakeFetch(200);
  assert.equal((await call('mark', [], f)).code, 0);
  assert.deepEqual(f.calls.map((c) => c.method), ['GET']);
});

test('mark: uploads the commit and pipeline when there is no record', async () => {
  const f = fakeFetch(404, 201);
  assert.equal((await call('mark', [], f)).code, 0);
  assert.equal(f.calls[1].method, 'PUT');
  assert.equal(f.calls[1].url, recordUrl());
  assert.equal(f.calls[1].token, 'token');
  assert.equal(f.calls[1].body, 'abc123 https://gitlab.example.org/p/-/pipelines/77\n');
});

test('mark: retries the upload on 5xx', async () => {
  const f = fakeFetch(404, 503, 503, 201);
  assert.equal((await call('mark', [], f)).code, 0);
  assert.deepEqual(f.calls.map((c) => c.method), ['GET', 'PUT', 'PUT', 'PUT']);
});

test('mark: a failed upload counts when the record exists afterwards', async () => {
  const net = new Error('socket hang up');
  const f = fakeFetch(404, net, net, net, 200);
  assert.equal((await call('mark', [], f)).code, 0);
  assert.deepEqual(f.calls.map((c) => c.method), ['GET', 'PUT', 'PUT', 'PUT', 'GET']);
});

test('mark: a refused upload without a record fails and names the registry', async () => {
  const f = fakeFetch(404, 403, 404);
  const { code, out } = await call('mark', [], f);
  assert.equal(code, 1);
  assert.match(out, /package registry not reachable or disabled/);
  assert.deepEqual(f.calls.map((c) => c.method), ['GET', 'PUT', 'GET']);
});
