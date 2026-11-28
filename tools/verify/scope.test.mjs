// node --test tools/verify/ (verify.js, CI-Job license:check)
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { mkdirSync, mkdtempSync, rmSync, unlinkSync, writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { afterEach, beforeEach, test } from 'node:test';

const { affectsBackend, backendCovered, backendFingerprint, readRecord, writeRecord } = createRequire(import.meta.url)('./scope.js');

let repo;
const write = (rel, text) => {
  mkdirSync(dirname(join(repo, rel)), { recursive: true });
  writeFileSync(join(repo, rel), text);
};
const git = (...args) => execFileSync('git', args, { cwd: repo, stdio: 'ignore' });

beforeEach(() => {
  repo = mkdtempSync(join(tmpdir(), 'verify-scope-'));
  git('init', '-q', '-b', 'main');
  write('.gitignore', '.claude/verify-results/\n');
  write('src/A.cs', 'class A {}');
  write('web/src/app.tsx', 'export const a = 1;');
  write('docs/X.md', '# x');
  git('add', '-A');
  git('-c', 'user.email=t@example.org', '-c', 'user.name=t', 'commit', '-qm', 'init');
});
afterEach(() => rmSync(repo, { recursive: true, force: true }));

test('web/, docs/ and Markdown are not backend, everything else is', () => {
  assert.equal(affectsBackend('web/src/app.tsx'), false);
  assert.equal(affectsBackend('web/e2e/browse.spec.ts'), false);
  assert.equal(affectsBackend('docs/api/openapi.json'), false);
  assert.equal(affectsBackend('src/Snugshelf.Data/CLAUDE.md'), false);
  assert.equal(affectsBackend('src/Snugshelf.Server/SnugshelfHost.cs'), true);
  assert.equal(affectsBackend('.claude/verify.js'), true);
  assert.equal(affectsBackend('webhooks/x.cs'), true);
});

test('frontend and docs edits keep the backend fingerprint', () => {
  const before = backendFingerprint(repo);
  write('web/src/app.tsx', 'export const a = 2;');
  write('web/src/new.tsx', 'export {};');
  write('docs/X.md', '# y');
  assert.equal(backendFingerprint(repo), before);
});

test('edited, new and deleted backend files change it', () => {
  const clean = backendFingerprint(repo);
  write('src/A.cs', 'class A { int x; }');
  const edited = backendFingerprint(repo);
  assert.notEqual(edited, clean);
  write('src/A.cs', 'class A {}');
  assert.equal(backendFingerprint(repo), clean);
  write('src/B.cs', 'class B {}');
  assert.notEqual(backendFingerprint(repo), clean);
  unlinkSync(join(repo, 'src/B.cs'));
  unlinkSync(join(repo, 'src/A.cs'));
  assert.notEqual(backendFingerprint(repo), clean);
});

test('committing the checked tree keeps the fingerprint, the record file does not enter it', () => {
  write('src/A.cs', 'class A { int y; }');
  const fp = backendFingerprint(repo);
  writeRecord(repo, fp, 'quick');
  git('add', '-A');
  git('-c', 'user.email=t@example.org', '-c', 'user.name=t', 'commit', '-qm', 'next');
  assert.equal(backendFingerprint(repo), fp);
});

test('outside git there is no fingerprint', () => {
  const plain = mkdtempSync(join(tmpdir(), 'verify-scope-plain-'));
  try {
    assert.equal(backendFingerprint(plain), null);
  } finally {
    rmSync(plain, { recursive: true, force: true });
  }
});

test('a quick record covers quick only, a full record covers both', () => {
  const fp = backendFingerprint(repo);
  writeRecord(repo, fp, 'quick');
  const quick = readRecord(repo);
  assert.equal(backendCovered(quick, fp, 'quick'), true);
  assert.equal(backendCovered(quick, fp, 'full'), false);
  writeRecord(repo, fp, 'full');
  const full = readRecord(repo);
  assert.equal(backendCovered(full, fp, 'quick'), true);
  assert.equal(backendCovered(full, fp, 'full'), true);
  assert.equal(backendCovered(full, 'other', 'full'), false);
  assert.equal(backendCovered(full, null, 'quick'), false);
  assert.equal(backendCovered(null, fp, 'quick'), false);
});
