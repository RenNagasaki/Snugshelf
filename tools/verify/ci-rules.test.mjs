// node --test tools/verify/ (verify.js, CI job license:check after `npm ci` in web/, which provides `yaml`)
// Rules the CI must keep so that the repo may carry `ci-verify: full` (rules/verify.md > CI modes): every job that
// publishes, mirrors or deploys needs the whole test chain, and the backend jobs skip only on a green record.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..', '..');
const YAML = createRequire(join(root, 'web', 'package.json'))('yaml');

const TEST_JOBS = ['test:web', 'license:check', 'test:server:pg18', 'migrations:check', 'openapi:check', 'smoke:image', 'e2e', 'scan:trivy'];
const GATED_STAGES = new Set(['mirror', 'publish', 'deploy', '.post']);
const BACKEND_JOBS = ['test:server:pg18', 'migrations:check', 'openapi:check'];
const INCLUDES = ['private/claude:tools/ci/privacy-gate.gitlab-ci.yml'];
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
    jobs[name] = { stage: 'test', ...job };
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
.base: { stage: build }
build:image: { extends: .base, needs: [test:web, license:check, test:server:pg18, migrations:check, openapi:check], script: [x] }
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
