// node --test tools/verify/ (verify.js, CI-Job license:check)
import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

const { affectsBackend } = createRequire(import.meta.url)('./scope.js');
const root = join(dirname(fileURLToPath(import.meta.url)), '..', '..');

function backendPaths() {
  const ci = readFileSync(join(root, '.gitlab-ci.yml'), 'utf8');
  const m = /# backend-paths:begin\n([\s\S]*?)# backend-paths:end/.exec(ci);
  assert.ok(m, 'Marken backend-paths:begin/end fehlen in .gitlab-ci.yml');
  return m[1].split('\n').map((l) => l.trim()).filter((l) => l.startsWith('- ')).map((l) => l.slice(2).trim());
}

// GitLab wertet rules:changes mit File.fnmatch (FNM_PATHNAME | FNM_DOTMATCH | FNM_EXTGLOB) aus.
function globToRegex(glob) {
  let re = '';
  for (let i = 0; i < glob.length; i++) {
    if (glob.startsWith('**/', i)) {
      re += '(?:.*/)?';
      i += 2;
    } else if (glob[i] === '*') re += '[^/]*';
    else if (glob[i] === '?') re += '[^/]';
    else re += glob[i].replace(/[.+^${}()|[\]\\]/g, '\\$&');
  }
  return new RegExp(`^${re}$`);
}

const matchers = backendPaths().map(globToRegex);
const isBackendInCi = (rel) => matchers.some((r) => r.test(rel));

test('every tracked backend file triggers the .NET jobs in CI', () => {
  const tracked = execFileSync('git', ['ls-files', '-z'], { cwd: root }).toString('utf8').split('\0').filter(Boolean);
  const missing = tracked.filter((f) => affectsBackend(f) && !isBackendInCi(f));
  assert.deepEqual(missing, [], 'in .gitlab-ci.yml unter backend-paths ergänzen');
});

test('frontend, docs and root Markdown do not trigger the .NET jobs', () => {
  for (const f of ['web/src/app.tsx', 'web/package-lock.json', 'docs/ROADMAP.md', 'docs/features/PLAYBACK.md', 'CLAUDE.md', 'LICENSE.md'])
    assert.equal(isBackendInCi(f), false, f);
});

test('API contract and nested backend files do trigger them', () => {
  for (const f of ['docs/api/openapi.json', 'src/Snugshelf.Server/Program.cs', 'src/A.cs', 'tests/x/y/z.cs', '.config/dotnet-tools.json', 'Dockerfile'])
    assert.equal(isBackendInCi(f), true, f);
});
