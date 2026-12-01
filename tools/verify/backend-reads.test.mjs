// node --test tools/verify/ (verify.js, CI job license:check)
// A .NET test that reads a repo file under web/ or docs/ outside the backend domain (scope.js) would be skipped on a
// frontend-only change although that change can break it. This guard finds such reads; cross checks of web files go
// through tests/Snugshelf.ArchitectureTests/WebContract/web-contract.json instead (web/tests/backend-contract.test.ts).
// Known limit: paths built in other ways (interpolation, helper methods) are not seen.
import assert from 'node:assert/strict';
import { readdirSync, readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join, relative } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..', '..');
const { affectsBackend } = createRequire(import.meta.url)('./scope.js');

const COMBINE = /Path\.(?:Combine|Join)\(\s*(?:RepoPaths\.Root|RepoRoot\(\)|root|Root)\s*,((?:\s*"[^"]*"\s*,?)+)/g;
const LITERAL = /"((?:web|docs)\/[^"]*)"/g;
const CSPROJ_ITEM = /(?:Include|Link|Update)="(?:\.\.[\\/])+((?:web|docs)[\\/][^"]*)"/g;

/** Repo paths under web/ or docs/ that a C# or csproj text reads. */
export function readPaths(text, kind) {
  const paths = [];
  if (kind === 'csproj') {
    for (const m of text.matchAll(CSPROJ_ITEM)) paths.push(m[1].replace(/\\/g, '/'));
    return paths;
  }
  for (const m of text.matchAll(COMBINE)) {
    const segments = [...m[1].matchAll(/"([^"]*)"/g)].map((s) => s[1]);
    if (segments[0] === 'web' || segments[0] === 'docs') paths.push(segments.join('/'));
  }
  for (const m of text.matchAll(LITERAL)) paths.push(m[1]);
  return paths;
}

/** True when the read path lies in the backend domain (a file, or a directory whose files all count). */
export function covered(path) {
  const last = path.split('/').pop() ?? '';
  return /\.[a-z0-9]+$/i.test(last) ? affectsBackend(path) : affectsBackend(`${path}/probe.json`);
}

function files(dir, out = []) {
  for (const e of readdirSync(dir, { withFileTypes: true })) {
    if (e.name === 'bin' || e.name === 'obj') continue;
    const full = join(dir, e.name);
    if (e.isDirectory()) files(full, out);
    else if (e.name.endsWith('.cs') || e.name.endsWith('.csproj')) out.push(full);
  }
  return out;
}

test('no .NET test reads a web/ or docs/ file outside the backend domain', () => {
  const offenders = [];
  for (const file of files(join(root, 'tests'))) {
    const kind = file.endsWith('.csproj') ? 'csproj' : 'cs';
    for (const p of readPaths(readFileSync(file, 'utf8'), kind)) {
      if (!covered(p)) offenders.push(`${relative(root, file)}: ${p}`);
    }
  }
  assert.deepEqual(offenders, []);
});

test('the guard finds Path.Combine, Path.Join, slash literals and csproj items', () => {
  assert.deepEqual(
    readPaths('Path.Combine(RepoPaths.Root, "web", "src", "i18n", "locales", language, "x.json")', 'cs'),
    ['web/src/i18n/locales'],
  );
  assert.deepEqual(readPaths('Path.Combine(root, "web", "index.html")', 'cs'), ['web/index.html']);
  assert.deepEqual(readPaths('Path.Join(RepoRoot(), "docs", "api", "openapi.json")', 'cs'), ['docs/api/openapi.json']);
  assert.deepEqual(readPaths('File.ReadAllText(Path.Combine(root, "web/src/player/x.json"))', 'cs'), ['web/src/player/x.json']);
  assert.deepEqual(readPaths('<None Include="..\\..\\web\\src\\player\\x.json" CopyToOutputDirectory="Always" />', 'csproj'), ['web/src/player/x.json']);
  assert.deepEqual(readPaths('/// reads <c>web/x.json</c> and new Device { Platform = "web" }', 'cs'), []);
});

test('the guard reports frontend paths and passes the backend domain', () => {
  assert.equal(covered('web/src/i18n/locales'), false);
  assert.equal(covered('web/index.html'), false);
  assert.equal(covered('web/src/player/x.json'), false);
  assert.equal(covered('docs/api/openapi.json'), true);
  assert.equal(covered('docs/features'), false);
});
