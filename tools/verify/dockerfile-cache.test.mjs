// node --test tools/verify/ (verify.js, CI-Job license:check)
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..', '..');

export function buildArgNames(ci) {
  return [...new Set([...ci.matchAll(/--build-arg\s+([A-Z_][A-Z0-9_]*)=/g)].map((m) => m[1]))];
}

// Buildkit gibt jedes ARG einer Stage an alle folgenden RUN als Umgebung weiter, sein Wert gehört zum Cache-Schlüssel.
// Ein Wert, der sich je Pipeline ändert, baut also jeden RUN dahinter neu, auch wenn der ihn gar nicht braucht.
export function runsInvalidatedByArgs(dockerfile, perBuildArgs) {
  const instructions = dockerfile.replace(/\\\r?\n/g, ' ').split(/\r?\n/).map((l) => l.trim()).filter((l) => l && !l.startsWith('#'));
  const problems = [];
  let declared = [];
  for (const line of instructions) {
    const [keyword] = line.split(/\s+/, 1);
    switch (keyword.toUpperCase()) {
      case 'FROM':
        declared = [];
        break;
      case 'ARG': {
        const name = line.slice(3).trim().split('=')[0];
        if (perBuildArgs.includes(name)) declared.push(name);
        break;
      }
      case 'RUN': {
        const unused = declared.filter((a) => !new RegExp(`\\$\\{?${a}\\b`).test(line));
        if (unused.length) problems.push(`${line.slice(0, 80)} … (unbenutzt: ${unused.join(', ')})`);
        break;
      }
    }
  }
  return problems;
}

test('build args of the CI are found', () => {
  const ci = readFileSync(join(root, '.gitlab-ci.yml'), 'utf8');
  assert.deepEqual(buildArgNames(ci).sort(), ['SOURCE_REVISION', 'SOURCE_URL', 'VERSION']);
});

test('no RUN in the Dockerfile follows a per-build ARG it does not use', () => {
  const ci = readFileSync(join(root, '.gitlab-ci.yml'), 'utf8');
  const dockerfile = readFileSync(join(root, 'Dockerfile'), 'utf8');
  assert.deepEqual(runsInvalidatedByArgs(dockerfile, buildArgNames(ci)), []);
});

test('the check flags an unused ARG, accepts a used one and resets at FROM', () => {
  const args = ['VERSION'];
  assert.equal(runsInvalidatedByArgs('FROM a\nARG VERSION=1\nRUN apt-get install x', args).length, 1);
  assert.deepEqual(runsInvalidatedByArgs('FROM a\nARG VERSION=1\nRUN build \\\n  /p:Version=$VERSION', args), []);
  assert.deepEqual(runsInvalidatedByArgs('FROM a\nARG VERSION\nRUN echo ${VERSION}', args), []);
  assert.deepEqual(runsInvalidatedByArgs('FROM a\nARG VERSION\nFROM b\nRUN apt-get install x', args), []);
  assert.deepEqual(runsInvalidatedByArgs('FROM a\nRUN apt-get install x\nARG VERSION\nLABEL v=$VERSION', args), []);
  assert.deepEqual(runsInvalidatedByArgs('FROM a\nARG OTHER\nRUN x', args), []);
});
