// node --test tools/verify/ (verify.js, CI job license:check after `npm ci` in web/, which provides `yaml`)
// Rules the CI must keep so that the repo may carry `ci-verify: full` (rules/verify.md > CI modes): every job that
// publishes, mirrors or deploys needs the whole test chain, and the backend jobs skip only on a green record.
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { createRequire } from 'node:module';
import { dirname, join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..', '..');
const YAML = createRequire(join(root, 'web', 'package.json'))('yaml');

const TEST_JOBS = ['test:web', 'license:check', 'test:server:pg18', 'migrations:check', 'openapi:check', 'openapi:breaking', 'smoke:image', 'e2e', 'scan:trivy'];
const GATED_STAGES = new Set(['mirror', 'publish', 'deploy', '.post']);
const BACKEND_JOBS = ['test:server:pg18', 'migrations:check', 'openapi:check'];
const INCLUDES = [
  'private/claude:tools/ci/privacy-gate.gitlab-ci.yml',
  'private/claude:tools/ci/github-mirror.gitlab-ci.yml',
  'private/claude:tools/ci/github-about.gitlab-ci.yml',
  'private/claude:tools/ci/site-check.gitlab-ci.yml',
];
// Included jobs are invisible here; the local key of an included gated job may only add needs, and the chain check
// runs on it with the stage and resource_group of the template. The site-check template (site-check without needs,
// so after every earlier stage; update-website needs only site-check) forbids a local key (site-check ci.own-job).
const INCLUDED_GATED = {
  'github-about': { stage: '.post', resource_group: 'github-mirror' },
  'mirror-to-github': { stage: 'mirror', resource_group: 'github-mirror' },
};
// Local keys of included jobs that must exist and set only `needs`; github-about's needs are all optional.
const OPTIONAL_NEEDS_ONLY = ['github-about'];
const NEEDS_ONLY = ['github-about', 'mirror-to-github', 'privacy-gate'];
// The template mirror job has no schedule guard; in the weekly schedule pipeline its commit is the unchanged head of
// main, so the fast-forward push changes nothing on GitHub.
const SCHEDULE_NOOP = new Set(['mirror-to-github']);
const SHORT_CIRCUIT = 'if [ "$BACKEND_COVERED" = "covered:$CI_PIPELINE_ID" ]; then';
const KEYWORDS = new Set(['stages', 'include', 'workflow', 'default', 'variables', 'image', 'services', 'cache', 'before_script', 'after_script']);

// GitLab's `!reference [job, key]` stays a marker here; the checks look at the entries around it.
const reference = { tag: '!reference', collection: 'seq', resolve: (seq) => ({ reference: seq.toJSON() }) };

function parse(text) {
  return YAML.parse(text, { merge: true, maxAliasCount: -1, customTags: [reference] });
}

/** Jobs with `extends` resolved (in order, recursively, the job's own keys win; GitLab merges hashes deeply). */
export function resolveJobs(config) {
  const merge = (a, b) => {
    const out = { ...a };
    for (const [k, v] of Object.entries(b)) {
      out[k] = v && typeof v === 'object' && !Array.isArray(v) && out[k] && typeof out[k] === 'object' && !Array.isArray(out[k]) ? merge(out[k], v) : v;
    }
    return out;
  };
  const resolve = (name, seen = []) => {
    assert.ok(!seen.includes(name), `extends cycle at ${name}`);
    const def = config[name];
    assert.ok(def, `unknown extends target ${name}`);
    const parents = def.extends === undefined ? [] : [def.extends].flat();
    let base = {};
    for (const parent of parents) base = merge(base, resolve(parent, [...seen, name]));
    const { extends: _ignored, ...own } = def;
    return merge(base, own);
  };
  const jobs = {};
  for (const name of Object.keys(config)) {
    if (name.startsWith('.') || KEYWORDS.has(name)) continue;
    const job = resolve(name);
    jobs[name] = { stage: 'test', ...INCLUDED_GATED[name], ...job };
  }
  return jobs;
}

const needNames = (job) => (job.needs ?? []).map((n) => (typeof n === 'string' ? n : n.job));

/** Test jobs that `name` does not reach through `needs`, for every gated job. */
export function missingChains(jobs) {
  const reach = (name, seen = new Set()) => {
    for (const n of needNames(jobs[name] ?? {})) {
      if (seen.has(n)) continue;
      seen.add(n);
      reach(n, seen);
    }
    return seen;
  };
  const problems = [];
  for (const [name, job] of Object.entries(jobs)) {
    if (!GATED_STAGES.has(job.stage) && !job.resource_group) continue;
    const reached = reach(name);
    for (const t of TEST_JOBS) if (!reached.has(t)) problems.push(`${name} does not need ${t}`);
  }
  return problems;
}

const config = parse(readFileSync(join(root, '.gitlab-ci.yml'), 'utf8'));
const jobs = resolveJobs(config);

test('every publish, mirror, deploy and .post job and every job with a resource_group needs the whole test chain', () => {
  assert.deepEqual(missingChains(jobs), []);
});

test('the chain check reports a publish job that skips e2e', () => {
  const synthetic = resolveJobs(parse(`
stages: [test, build, verify, publish]
test:web: { stage: test, script: [x] }
license:check: { stage: test, script: [x] }
test:server:pg18: { stage: test, script: [x] }
migrations:check: { stage: test, script: [x] }
openapi:check: { stage: test, script: [x] }
openapi:breaking: { stage: test, script: [x] }
.base: { stage: build }
build:image: { extends: .base, needs: [test:web, license:check, test:server:pg18, migrations:check, openapi:check, openapi:breaking], script: [x] }
smoke:image: { stage: verify, needs: [build:image], script: [x] }
e2e: { stage: verify, needs: [build:image], script: [x] }
scan:trivy: { stage: verify, needs: [build:image], script: [x] }
publish:ok: { stage: publish, needs: [smoke:image, e2e, scan:trivy], script: [x] }
publish:bad: { stage: publish, needs: [smoke:image, scan:trivy], script: [x] }
upload: { stage: build, resource_group: r, needs: [], script: [x] }
`));
  assert.equal(synthetic['build:image'].stage, 'build');
  assert.deepEqual(missingChains(synthetic), ['publish:bad does not need e2e', ...TEST_JOBS.map((t) => `upload does not need ${t}`)]);
});

test('includes are only the allowed ones (an included job is invisible to the chain check)', () => {
  const includes = [config.include ?? []].flat().map((i) => (typeof i === 'string' ? i : `${i.project}:${i.file}`));
  assert.deepEqual(includes, INCLUDES);
});

test('the local key of an included job sets only needs, so the chain check sees the real job', () => {
  for (const name of NEEDS_ONLY) {
    const def = config[name];
    assert.ok(def, `${name} has no local key: the chain check cannot see the included job`);
    assert.deepEqual(Object.keys(def), ['needs'], `${name} sets more than needs and overrides the template`);
  }
  for (const name of OPTIONAL_NEEDS_ONLY) {
    for (const need of config[name].needs) assert.equal(need.optional, true, `${name} needs ${need.job ?? need} without optional: true`);
  }
});

test('mirror-to-github needs privacy-gate, and every job it needs runs in every pipeline the mirror runs in', () => {
  const needs = needNames(config['mirror-to-github']);
  assert.ok(needs.includes('privacy-gate'), 'mirror-to-github does not need privacy-gate');
  for (const need of config['mirror-to-github'].needs) assert.ok(typeof need === 'string' || !need.optional, `mirror-to-github needs ${need.job} optionally`);
  for (const name of needs) {
    const job = jobs[name];
    assert.ok(job, `mirror-to-github needs the unknown job ${name}`);
    assert.equal(job.rules, undefined, `${name} has rules and may be missing from a main, tag or schedule pipeline`);
    assert.notEqual(job.when, 'manual', `${name} only starts by hand`);
  }
});

const SCHEDULE_NEVER = { if: '$CI_PIPELINE_SOURCE == "schedule"', when: 'never' };

/** Mirror, publish and deploy jobs that a schedule pipeline would start without a hand on the button. */
export function scheduleUnguarded(jobs) {
  return Object.entries(jobs)
    .filter(([name, job]) => ['mirror', 'publish', 'deploy'].includes(job.stage) && job.when !== 'manual' && !SCHEDULE_NOOP.has(name))
    .filter(([, job]) => !(job.rules?.length && job.rules.every((rule) => rule.when === 'manual')))
    .filter(([, job]) => !job.rules || JSON.stringify(job.rules[0]) !== JSON.stringify(SCHEDULE_NEVER))
    .map(([name]) => name);
}

test('no mirror, publish or deploy job except the no-op template mirror runs in the weekly github-about schedule pipeline', () => {
  assert.deepEqual(scheduleUnguarded(jobs), []);
});

test('the schedule check reports a deploy job without the guard and skips jobs that only start by hand', () => {
  const synthetic = resolveJobs(parse(`
guarded: { stage: publish, rules: [{ if: '$CI_PIPELINE_SOURCE == "schedule"', when: never }, { if: $CI_COMMIT_BRANCH }], script: [x] }
by-hand: { stage: publish, when: manual, script: [x] }
by-rule: { stage: publish, rules: [{ if: $CI_COMMIT_BRANCH, when: manual }], script: [x] }
open: { stage: deploy, rules: [{ if: $CI_COMMIT_BRANCH }], script: [x] }
bare: { stage: deploy, script: [x] }
mirror: { stage: mirror, rules: [{ if: $CI_COMMIT_BRANCH }], script: [x] }
mirror-to-github: { needs: [privacy-gate] }
`));
  assert.deepEqual(scheduleUnguarded(synthetic), ['open', 'bare', 'mirror']);
});

test('the chain check treats an included gated job as .post', () => {
  const synthetic = resolveJobs(parse(`
smoke:image: { stage: verify, script: [x] }
github-about: { needs: [{ job: smoke:image, optional: true }] }
`));
  assert.equal(synthetic['github-about'].stage, '.post');
  assert.deepEqual(missingChains(synthetic), TEST_JOBS.filter((t) => t !== 'smoke:image').map((t) => `github-about does not need ${t}`));
});

test('backend:fingerprint hands the record status to the backend jobs as dotenv', () => {
  const fp = jobs['backend:fingerprint'];
  assert.ok(fp, 'job backend:fingerprint missing');
  assert.deepEqual(fp.script, ['node tools/verify/backend-green.mjs status backend.env']);
  assert.equal(fp.artifacts?.reports?.dotenv, 'backend.env');
  assert.deepEqual(needNames(fp), []);
});

test('the backend jobs short-circuit only on a record bound to this pipeline, pg19 never', () => {
  for (const name of BACKEND_JOBS) {
    const job = jobs[name];
    assert.ok(String(job.before_script?.[0] ?? '').startsWith(SHORT_CIRCUIT), `${name}: first before_script entry is not the short-circuit`);
    assert.ok(needNames(job).includes('backend:fingerprint'), `${name} does not need backend:fingerprint`);
    assert.equal(job.rules, undefined, `${name} has rules: it must exist in every pipeline`);
  }
  const pg19 = jobs['test:server:pg19'];
  assert.ok(!(pg19.before_script ?? []).some((line) => String(line).includes('BACKEND_COVERED')), 'test:server:pg19 must always run in full');
});

test('backend:green writes the record only after the backend jobs and the tools tests', () => {
  const green = jobs['backend:green'];
  assert.ok(green, 'job backend:green missing');
  assert.deepEqual(green.script, ['node tools/verify/backend-green.mjs mark']);
  assert.deepEqual([...needNames(green)].sort(), [...BACKEND_JOBS, 'license:check'].sort());
});

test('build:image needs the backend jobs without optional, and no job skips by changed paths', () => {
  for (const name of BACKEND_JOBS) {
    const need = jobs['build:image'].needs.find((n) => (typeof n === 'string' ? n : n.job) === name);
    assert.ok(need, `build:image does not need ${name}`);
    assert.ok(typeof need === 'string' || !need.optional, `build:image needs ${name} optionally`);
  }
  for (const [name, def] of Object.entries(config)) {
    for (const rule of def?.rules ?? []) assert.equal(rule.changes, undefined, `${name} has a changes rule`);
  }
});

test('openapi:breaking blocks the chain in every pipeline and checks the pinned oasdiff before use, openapi:breaking:main never blocks', () => {
  const gate = jobs['openapi:breaking'];
  assert.ok(gate, 'job openapi:breaking missing');
  assert.equal(gate.stage, 'test');
  assert.deepEqual(needNames(gate), []);
  assert.equal(gate.rules, undefined, 'openapi:breaking has rules: it must exist in every pipeline');
  assert.ok(!gate.allow_failure, 'openapi:breaking must block');
  assert.ok(!(gate.before_script ?? []).some((line) => String(line).includes('BACKEND_COVERED')), 'openapi:breaking must never short-circuit');
  assert.equal(gate.variables.GIT_DEPTH, '0');
  assert.match(gate.variables.OASDIFF_VERSION, /^\d+\.\d+\.\d+$/);
  assert.match(gate.variables.OASDIFF_SHA256, /^[0-9a-f]{64}$/);
  const checksum = gate.before_script.findIndex((line) => String(line).includes('sha256sum -c'));
  const unpack = gate.before_script.findIndex((line) => String(line).startsWith('tar '));
  assert.ok(checksum >= 0 && checksum < unpack, 'the oasdiff archive is unpacked before its checksum is checked');
  assert.deepEqual(gate.script, ['node tools/ci/openapi-breaking.mjs release']);
  const need = jobs['build:image'].needs.find((n) => (typeof n === 'string' ? n : n.job) === 'openapi:breaking');
  assert.ok(need && (typeof need === 'string' || !need.optional), 'build:image does not need openapi:breaking without optional');

  const main = jobs['openapi:breaking:main'];
  assert.ok(main, 'job openapi:breaking:main missing');
  assert.equal(main.allow_failure, true);
  assert.deepEqual(main.rules, [{ if: '$CI_COMMIT_BRANCH == $CI_DEFAULT_BRANCH' }]);
  assert.deepEqual(main.script, ['node tools/ci/openapi-breaking.mjs parent']);
  const dependents = Object.entries(jobs).filter(([, job]) => needNames(job).includes('openapi:breaking:main')).map(([name]) => name);
  assert.deepEqual(dependents, [], 'no job may wait for the non-blocking openapi:breaking:main');
});

const scriptText = (job) => (job.script ?? []).map(String);

test('build:image builds only through build(), which passes the signing secret and the expected key fingerprint', () => {
  const script = scriptText(jobs['build:image']);
  const builds = script.join('\n').match(/docker buildx build/g) ?? [];
  assert.equal(builds.length, 1, 'every docker buildx build call must go through build()');
  const fn = script.find((entry) => entry.includes('build() {'));
  assert.ok(fn, 'build:image has no build() function');
  assert.match(fn, /docker buildx build [^}]*\$\{SIGNING_SECRET:\+--secret "\$SIGNING_SECRET"\}/);
  assert.match(fn, /docker buildx build [^}]*--build-arg FIRST_PARTY_KEY_FINGERPRINT="\$KEY_FINGERPRINT"/);
  const calls = fn.split('\n').filter((line) => /^\s*(build |.*\bbuild --)/.test(line) && !line.includes('docker buildx build'));
  assert.ok(calls.length >= 2, `expected the cache and the push call of build(), found ${calls.length}`);
});

test('the pinned first-party key fingerprint is TBD or a SHA-256 hex', () => {
  assert.match(String(config.variables.SNUGSHELF_FIRST_PARTY_KEY_FINGERPRINT), /^(TBD|[0-9a-f]{64})$/);
});

/** Runs the signing-key entry of build:image in sh and returns its exit code and the values it hands to build(). */
function signingRule(env) {
  const entry = scriptText(jobs['build:image']).find((e) => e.includes('SIGNING_SECRET=') && e.includes('KEY_FINGERPRINT='));
  assert.ok(entry, 'build:image has no signing-key entry');
  const r = spawnSync('sh', ['-c', `${entry}\nprintf '%s|%s' "$KEY_FINGERPRINT" "$SIGNING_SECRET"`], {
    encoding: 'utf8',
    env: { PATH: process.env.PATH, CI_DEFAULT_BRANCH: 'main', ...env },
  });
  return { status: r.status, values: r.status === 0 ? r.stdout.split('\n').at(-1) : null, output: r.stdout + r.stderr };
}

test('build:image requires the signing key and a pinned fingerprint on the default branch and on tags, other branches may go without', () => {
  const dir = mkdtempSync(join(tmpdir(), 'ci-rules-key-'));
  try {
    const key = join(dir, 'key');
    writeFileSync(key, 'not a real key\n');
    const empty = join(dir, 'empty');
    writeFileSync(empty, '');
    const fp = 'a'.repeat(64);
    const cases = [
      [{ CI_COMMIT_BRANCH: 'feature' }, 0, '|'],
      [{ CI_COMMIT_BRANCH: 'feature', SNUGSHELF_ADDON_SIGNING_KEY: key, SNUGSHELF_FIRST_PARTY_KEY_FINGERPRINT: fp }, 0, `|id=addon_signing_key,src=${key}`],
      [{ CI_COMMIT_BRANCH: 'main', SNUGSHELF_FIRST_PARTY_KEY_FINGERPRINT: fp }, 1, null],
      [{ CI_COMMIT_BRANCH: 'main', SNUGSHELF_ADDON_SIGNING_KEY: empty, SNUGSHELF_FIRST_PARTY_KEY_FINGERPRINT: fp }, 1, null],
      [{ CI_COMMIT_BRANCH: 'main', SNUGSHELF_ADDON_SIGNING_KEY: key, SNUGSHELF_FIRST_PARTY_KEY_FINGERPRINT: 'TBD' }, 1, null],
      [{ CI_COMMIT_BRANCH: 'main', SNUGSHELF_ADDON_SIGNING_KEY: key }, 1, null],
      [{ CI_COMMIT_BRANCH: 'main', SNUGSHELF_ADDON_SIGNING_KEY: key, SNUGSHELF_FIRST_PARTY_KEY_FINGERPRINT: fp }, 0, `${fp}|id=addon_signing_key,src=${key}`],
      [{ CI_COMMIT_TAG: 'v1.0.0', SNUGSHELF_FIRST_PARTY_KEY_FINGERPRINT: fp }, 1, null],
      [{ CI_COMMIT_TAG: 'v1.0.0', SNUGSHELF_ADDON_SIGNING_KEY: key, SNUGSHELF_FIRST_PARTY_KEY_FINGERPRINT: 'TBD' }, 1, null],
      [{ CI_COMMIT_TAG: 'v1.0.0', SNUGSHELF_ADDON_SIGNING_KEY: key, SNUGSHELF_FIRST_PARTY_KEY_FINGERPRINT: fp }, 0, `${fp}|id=addon_signing_key,src=${key}`],
    ];
    for (const [env, status, values] of cases) {
      const result = signingRule(env);
      assert.equal(result.status, status, `${JSON.stringify(env)}: ${result.output}`);
      assert.equal(result.values, values, JSON.stringify(env));
    }
  } finally {
    rmSync(dir, { recursive: true, force: true });
  }
});

test('license:check runs the tools tests in full with dotnet, so first-party-pack.test.mjs is not skipped in CI, under its own timeout', () => {
  const job = jobs['license:check'];
  assert.match(job.image, /^mcr\.microsoft\.com\/dotnet\/sdk:/);
  assert.ok(scriptText(job).some((line) => line.includes('node --test') && line.includes('"tools/verify/*.test.mjs"')));
  assert.ok(!JSON.stringify(job).includes('VERIFY_LEVEL'), 'license:check must not set VERIFY_LEVEL');
  assert.match(String(job.timeout), /^\d+m$/);
  assert.ok(Number.parseInt(job.timeout, 10) > 15, 'license:check keeps the default 15m timeout');
});

test('smoke:image checks the bundled addons with the admin of the Postgres container', () => {
  const script = scriptText(jobs['smoke:image']).join('\n').replace(/\\\n\s*/g, '');
  const started = script.indexOf('SNUGSHELF__Setup__AdminUser=admin');
  const check = script.search(/^docker run --rm -i --network container:"\$SNUGPG" .*node --input-type=module - http:\/\/127\.0\.0\.1:8420\/ admin < tools\/ci\/smoke-addons\.mjs$/m);
  assert.ok(started >= 0 && check > started, `started ${started}, check ${check}`);
});
