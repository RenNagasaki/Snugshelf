// node --test tools/verify/ (verify.js, CI job license:check). git and oasdiff are injected; the CI job openapi:breaking
// runs the real oasdiff on the fixture pair in tools/verify/fixtures/openapi-breaking/.
import assert from 'node:assert/strict';
import { existsSync, mkdtempSync, readFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { ALLOWED, FIXTURE_BASE, SPEC, run } from '../ci/openapi-breaking.mjs';

const FIXTURE_FINDING = { id: 'response-required-property-removed', text: 'removed the required property `name` from the response with the `200` status', level: 3, operation: 'GET', path: '/api/v1/things/{id}', fingerprint: 'fx' };
const REMOVED_OP = { id: 'api-removed-without-deprecation', text: 'API removed without deprecation', level: 3, operation: 'DELETE', path: '/api/v1/items/{id}', fingerprint: 'a1' };
const REMOVED_PROP = { id: 'response-required-property-removed', text: 'removed the required property `title` from the response with the `200` status', level: 3, operation: 'GET', path: '/api/v1/items/{id}', fingerprint: 'b2' };

const done = (stdout = '') => ({ status: 0, stdout, stderr: '' });
const failed = (stderr) => ({ status: 128, stdout: '', stderr });

/** A clone with tags, commits and the spec per commit. */
function fakeGit({ shallow = 'false', tag = done('v1.2.0\n'), commits = ['v1.2.0', 'HEAD^', 'abc123'], files = { 'v1.2.0': '{"base":"v1.2.0"}', 'HEAD^': '{"base":"HEAD^"}', abc123: '{"base":"abc123"}' } } = {}) {
  return (args) => {
    const [cmd, ...rest] = args;
    if (cmd === 'rev-parse' && rest[0] === '--is-shallow-repository') return done(`${shallow}\n`);
    if (cmd === 'describe') return tag;
    if (cmd === 'rev-parse' && rest[0] === '--verify') return commits.includes(rest[2].replace('^{commit}', '')) ? done('sha\n') : { status: 1, stdout: '', stderr: '' };
    const [ref, path] = rest.at(-1).split(':');
    if (cmd === 'cat-file') return path === SPEC && ref in files ? done() : failed(`fatal: path '${path}' does not exist in '${ref}'`);
    if (cmd === 'show') return done(files[ref]);
    throw new Error(`unexpected git call: ${args.join(' ')}`);
  };
}

/** oasdiff that reports `found` against any base, `kept` of it with the ignore file, and records the compared bases. */
function fakeOasdiff({ fixture = done(JSON.stringify([FIXTURE_FINDING])), found = [], kept = found, text = '', status = kept.length ? 1 : 0 } = {}) {
  const bases = [];
  const call = (args) => {
    if (args[1] === FIXTURE_BASE) return fixture;
    bases.push(readFileSync(args[1], 'utf8'));
    assert.equal(args[2], SPEC);
    const ignoring = args.includes('--err-ignore') && args[args.indexOf('--err-ignore') + 1] === ALLOWED;
    if (args.includes('--format')) return done(JSON.stringify(ignoring ? kept : found));
    assert.ok(ignoring && args.includes('--fail-on') && args[args.indexOf('--fail-on') + 1] === 'ERR', `unexpected oasdiff call: ${args.join(' ')}`);
    return { status, stdout: text, stderr: '' };
  };
  return Object.assign(call, { bases });
}

function exec(mode, { git = fakeGit(), oasdiff = fakeOasdiff(), env = {}, workDir } = {}) {
  const out = [];
  const err = [];
  const code = run(mode, { git, oasdiff, env, log: (l) => out.push(l), error: (l) => err.push(l), ...(workDir ? { workDir } : {}) });
  return { code, out, err };
}

test('release mode compares with the spec at the newest v* tag and passes without findings', () => {
  const oasdiff = fakeOasdiff({ text: 'No breaking changes to report' });
  const r = exec('release', { oasdiff });
  assert.equal(r.code, 0);
  assert.deepEqual(oasdiff.bases, ['{"base":"v1.2.0"}', '{"base":"v1.2.0"}', '{"base":"v1.2.0"}']);
  assert.deepEqual(r.out, ['openapi:breaking: comparing docs/api/openapi.json with v1.2.0 (release)', 'No breaking changes to report']);
});

test('release mode without a v* tag prints the notice and passes', () => {
  const oasdiff = fakeOasdiff();
  const r = exec('release', { git: fakeGit({ tag: failed('fatal: No names found, cannot describe anything.') }), oasdiff });
  assert.equal(r.code, 0);
  assert.deepEqual(r.out, ['openapi:breaking: no release tag yet, nothing to compare']);
  assert.deepEqual(oasdiff.bases, []);
});

test('release mode fails on a shallow clone instead of reporting no tag', () => {
  const r = exec('release', { git: fakeGit({ shallow: 'true', tag: failed('fatal: No names found, cannot describe anything.') }) });
  assert.equal(r.code, 2);
  assert.deepEqual(r.err, ['openapi:breaking: shallow clone: tags may be missing, set GIT_DEPTH to 0']);
});

test('release mode fails when git describe fails for another reason', () => {
  const r = exec('release', { git: fakeGit({ tag: failed('fatal: not a git repository') }) });
  assert.equal(r.code, 2);
  assert.deepEqual(r.err, ['openapi:breaking: git describe failed: fatal: not a git repository']);
});

test('a spec missing at the base prints the notice and passes', () => {
  const oasdiff = fakeOasdiff();
  const r = exec('release', { git: fakeGit({ files: {} }), oasdiff });
  assert.equal(r.code, 0);
  assert.deepEqual(r.out, ['openapi:breaking: docs/api/openapi.json does not exist at v1.2.0, nothing to compare']);
  assert.deepEqual(oasdiff.bases, []);
});

test('parent mode compares with CI_COMMIT_BEFORE_SHA', () => {
  const oasdiff = fakeOasdiff();
  const r = exec('parent', { oasdiff, env: { CI_COMMIT_BEFORE_SHA: 'abc123' } });
  assert.equal(r.code, 0);
  assert.equal(oasdiff.bases[0], '{"base":"abc123"}');
  assert.equal(r.out[0], 'openapi:breaking: comparing docs/api/openapi.json with abc123 (parent)');
});

test('parent mode falls back to HEAD^ when the before sha is all zeros or unset', () => {
  for (const env of [{ CI_COMMIT_BEFORE_SHA: '0000000000000000000000000000000000000000' }, {}]) {
    const oasdiff = fakeOasdiff();
    const r = exec('parent', { oasdiff, env });
    assert.equal(r.code, 0);
    assert.equal(oasdiff.bases[0], '{"base":"HEAD^"}');
  }
});

test('a base commit missing from the clone is a setup error', () => {
  const r = exec('parent', { env: { CI_COMMIT_BEFORE_SHA: 'deadbeef' } });
  assert.equal(r.code, 2);
  assert.deepEqual(r.err, ['openapi:breaking: base commit deadbeef not found in this clone']);
});

test('the run fails before any comparison when oasdiff does not report the fixture removal', () => {
  for (const fixture of [done('[]'), done(JSON.stringify([{ ...FIXTURE_FINDING, id: 'response-property-removed' }])), { status: 127, stdout: '', stderr: 'oasdiff: not found' }]) {
    const oasdiff = fakeOasdiff({ fixture });
    const r = exec('release', { oasdiff });
    assert.equal(r.code, 2);
    assert.match(r.err[0], /^openapi:breaking: oasdiff did not report the removed required response property of the fixture pair/);
    assert.deepEqual(oasdiff.bases, []);
    assert.deepEqual(r.out, []);
  }
});

test('oasdiff exit 1 on a breaking change is passed through with its findings', () => {
  const text = '2 changes: 2 error, 0 warning, 0 info\nerror\t[api-removed-without-deprecation] ...';
  const r = exec('release', { oasdiff: fakeOasdiff({ found: [REMOVED_OP, REMOVED_PROP], text }) });
  assert.equal(r.code, 1);
  assert.deepEqual(r.out, ['openapi:breaking: comparing docs/api/openapi.json with v1.2.0 (release)', text]);
});

test('a change listed in the allow file passes and is printed as allowed, an unlisted one still fails', () => {
  const allowed = exec('release', { oasdiff: fakeOasdiff({ found: [REMOVED_PROP], kept: [], text: 'No breaking changes to report' }) });
  assert.equal(allowed.code, 0);
  assert.deepEqual(allowed.out, [
    'openapi:breaking: comparing docs/api/openapi.json with v1.2.0 (release)',
    'openapi:breaking: allowed by docs/api/breaking-allowed.txt: error [response-required-property-removed] GET /api/v1/items/{id}: removed the required property `title` from the response with the `200` status',
    'No breaking changes to report',
  ]);

  const partly = exec('release', { oasdiff: fakeOasdiff({ found: [REMOVED_PROP, REMOVED_OP], kept: [REMOVED_OP], text: 'x' }) });
  assert.equal(partly.code, 1);
  assert.equal(partly.out.filter((l) => l.includes('allowed by')).length, 1);
});

test('the temporary base file is removed after the comparison', () => {
  const dir = mkdtempSync(join(tmpdir(), 'openapi-breaking-test-'));
  const r = exec('release', { workDir: () => dir });
  assert.equal(r.code, 0);
  assert.equal(existsSync(dir), false);
});

test('an unknown mode is a usage error', () => {
  const r = exec('tag');
  assert.equal(r.code, 2);
  assert.deepEqual(r.err, ['usage: node tools/ci/openapi-breaking.mjs release|parent']);
});
