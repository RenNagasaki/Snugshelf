#!/usr/bin/env node
// Breaking changes of /api/v1 with oasdiff (D157 (8), DEPLOYMENT "Publishing (D23)").
// node tools/ci/openapi-breaking.mjs release|parent
//   release: base = docs/api/openapi.json at the newest v* tag reachable from HEAD (none: notice, exit 0)
//   parent:  base = the file at $CI_COMMIT_BEFORE_SHA (unset or all zeros: HEAD^)
// Exit: 0 no breaking change (or nothing to compare), oasdiff's exit code on findings, 2 on a setup error.
import { spawnSync } from 'node:child_process';
import { mkdtempSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

export const SPEC = 'docs/api/openapi.json';
export const ALLOWED = 'docs/api/breaking-allowed.txt';
export const FIXTURE_BASE = 'tools/verify/fixtures/openapi-breaking/base.json';
export const FIXTURE_REVISION = 'tools/verify/fixtures/openapi-breaking/revision.json';
const FIXTURE_EXPECTED = { id: 'response-required-property-removed', operation: 'GET', path: '/api/v1/things/{id}' };
const NO_TAG = /no names found|no tags can describe|cannot describe anything/i;

const ok = (r) => r.status === 0;

/** The base commit to compare against, or a notice/error result when there is none. */
function selectBase(mode, { git, env }) {
  if (mode === 'release') {
    const shallow = git(['rev-parse', '--is-shallow-repository']);
    if (!ok(shallow)) return { error: `git rev-parse failed: ${shallow.stderr.trim()}` };
    if (shallow.stdout.trim() === 'true') return { error: 'shallow clone: tags may be missing, set GIT_DEPTH to 0' };
    const tag = git(['describe', '--tags', '--abbrev=0', '--match', 'v*']);
    if (ok(tag)) return { ref: tag.stdout.trim() };
    if (NO_TAG.test(tag.stderr)) return { notice: 'openapi:breaking: no release tag yet, nothing to compare' };
    return { error: `git describe failed: ${tag.stderr.trim()}` };
  }
  const before = (env.CI_COMMIT_BEFORE_SHA ?? '').trim();
  return { ref: before && !/^0+$/.test(before) ? before : 'HEAD^' };
}

/** Parses oasdiff's JSON change list; null when the call failed or printed no list. */
function changes(result) {
  if (!ok(result)) return null;
  try {
    const parsed = JSON.parse(result.stdout || '[]');
    return Array.isArray(parsed) ? parsed : null;
  } catch {
    return null;
  }
}

const key = (c) => c.fingerprint ?? `${c.id}|${c.operation}|${c.path}|${c.text}`;
const LEVELS = { 1: 'info', 2: 'warning', 3: 'error' };

/**
 * git(args) and oasdiff(args) return { status, stdout, stderr }; paths are relative to the repo root.
 * Returns the exit code.
 */
export function run(mode, { git, oasdiff, env = {}, log = console.log, error = console.error, workDir = () => mkdtempSync(join(tmpdir(), 'openapi-breaking-')) }) {
  if (mode !== 'release' && mode !== 'parent') {
    error('usage: node tools/ci/openapi-breaking.mjs release|parent');
    return 2;
  }

  const fixture = oasdiff(['breaking', FIXTURE_BASE, FIXTURE_REVISION, '--format', 'json']);
  const fixtureChanges = changes(fixture);
  const detected = fixtureChanges?.some((c) => c.id === FIXTURE_EXPECTED.id && c.operation === FIXTURE_EXPECTED.operation && c.path === FIXTURE_EXPECTED.path);
  if (!detected) {
    error(`openapi:breaking: oasdiff did not report the removed required response property of the fixture pair (${FIXTURE_BASE} -> ${FIXTURE_REVISION}); exit ${fixture.status}`);
    if (fixture.stdout) error(fixture.stdout.trim());
    if (fixture.stderr) error(fixture.stderr.trim());
    return 2;
  }

  const base = selectBase(mode, { git, env });
  if (base.error) {
    error(`openapi:breaking: ${base.error}`);
    return 2;
  }
  if (base.notice) {
    log(base.notice);
    return 0;
  }
  if (!ok(git(['rev-parse', '--verify', '--quiet', `${base.ref}^{commit}`]))) {
    error(`openapi:breaking: base commit ${base.ref} not found in this clone`);
    return 2;
  }
  if (!ok(git(['cat-file', '-e', `${base.ref}:${SPEC}`]))) {
    log(`openapi:breaking: ${SPEC} does not exist at ${base.ref}, nothing to compare`);
    return 0;
  }
  const content = git(['show', `${base.ref}:${SPEC}`]);
  if (!ok(content)) {
    error(`openapi:breaking: git show ${base.ref}:${SPEC} failed: ${content.stderr.trim()}`);
    return 2;
  }

  const dir = workDir();
  try {
    const baseFile = join(dir, `openapi-${mode}-base.json`);
    writeFileSync(baseFile, content.stdout);
    log(`openapi:breaking: comparing ${SPEC} with ${base.ref} (${mode})`);

    const all = changes(oasdiff(['breaking', baseFile, SPEC, '--format', 'json']));
    const kept = changes(oasdiff(['breaking', baseFile, SPEC, '--format', 'json', '--err-ignore', ALLOWED]));
    if (all && kept) {
      const keptKeys = new Set(kept.map(key));
      for (const c of all.filter((c) => !keptKeys.has(key(c)))) {
        log(`openapi:breaking: allowed by ${ALLOWED}: ${LEVELS[c.level] ?? c.level} [${c.id}] ${c.operation} ${c.path}: ${c.text}`);
      }
    }

    const result = oasdiff(['breaking', baseFile, SPEC, '--fail-on', 'ERR', '--err-ignore', ALLOWED]);
    if (result.stdout) log(result.stdout.trimEnd());
    if (result.stderr) error(result.stderr.trimEnd());
    return result.status;
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
}

function spawner(command, cwd) {
  return (args) => {
    const r = spawnSync(command, args, { cwd, encoding: 'utf8', maxBuffer: 64 * 1024 * 1024 });
    if (r.error) return { status: 127, stdout: '', stderr: `${command}: ${r.error.message}` };
    return { status: r.status ?? 1, stdout: r.stdout, stderr: r.stderr };
  };
}

if (process.argv[1] && fileURLToPath(import.meta.url) === process.argv[1]) {
  const root = join(dirname(fileURLToPath(import.meta.url)), '..', '..');
  process.exitCode = run(process.argv[2], { git: spawner('git', root), oasdiff: spawner('oasdiff', root), env: process.env });
}
