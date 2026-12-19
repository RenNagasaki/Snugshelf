#!/usr/bin/env node
// Backend green record of the CI (DEPLOYMENT "Coverage of the full check"): a generic package
// `backend-green/<fingerprint>` in this project's package registry says that a pipeline ran the backend jobs green for
// exactly these backend files (scope.js treeFingerprint of the commit).
//   status <dotenv>  writes BACKEND_FP and BACKEND_COVERED for the backend jobs (backend:fingerprint)
//   mark             uploads the record after green backend jobs (backend:green)
import { writeFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { dirname, join } from 'node:path';
import { fileURLToPath } from 'node:url';

const repoRoot = join(dirname(fileURLToPath(import.meta.url)), '..', '..');
const { treeFingerprint } = createRequire(import.meta.url)('./scope.js');

const REQUIRED = ['CI_API_V4_URL', 'CI_PROJECT_ID', 'CI_JOB_TOKEN', 'CI_PIPELINE_ID'];
const PUT_ATTEMPTS = 3;
const RETRY_MS = 5000;

function recordUrl(env, fp) {
  return `${env.CI_API_V4_URL}/projects/${encodeURIComponent(env.CI_PROJECT_ID)}/packages/generic/backend-green/${fp}/green.txt`;
}

async function request(fetchFn, method, url, env, body) {
  try {
    const res = await fetchFn(url, { method, headers: { 'JOB-TOKEN': env.CI_JOB_TOKEN }, body });
    return { status: res.status };
  } catch (err) {
    return { status: 0, error: err instanceof Error ? err.message : String(err) };
  }
}

const describe = (r) => (r.status === 0 ? `network error (${r.error})` : `HTTP ${r.status}`);

/**
 * Runs one command. Returns the exit code: 0 done, 1 failed, 2 wrong call or configuration (nothing requested).
 * `fingerprint` defaults to the commit fingerprint of `root`.
 */
export async function run(command, args, { env, root = repoRoot, fetch: fetchFn = fetch, log = console.log, sleep, fingerprint } = {}) {
  const wait = sleep ?? ((ms) => new Promise((resolve) => setTimeout(resolve, ms)));
  if (command !== 'status' && command !== 'mark') {
    log('usage: backend-green.mjs status <dotenv-file> | mark');
    return 2;
  }
  if (command === 'status' && !args[0]) {
    log('backend-green: status needs the dotenv file');
    return 2;
  }
  const missing = REQUIRED.filter((name) => !env[name]);
  if (missing.length) {
    log(`backend-green: missing CI variables ${missing.join(', ')}`);
    return 2;
  }
  const fp = fingerprint === undefined ? treeFingerprint(root) : fingerprint;
  if (typeof fp !== 'string' || !/^[0-9a-f]{40}$/.test(fp)) {
    log(`backend-green: no valid backend fingerprint (${String(fp)})`);
    return 2;
  }
  const url = recordUrl(env, fp);

  if (command === 'status') {
    let covered = '0';
    if (env.CI_COMMIT_TAG || env.CI_PIPELINE_SOURCE !== 'push') {
      log(`backend-green: ${env.CI_COMMIT_TAG ? 'tag' : `pipeline source ${env.CI_PIPELINE_SOURCE ?? 'unknown'}`}, backend runs in full (${fp})`);
    } else {
      const r = await request(fetchFn, 'GET', url, env);
      if (r.status === 200) {
        covered = `covered:${env.CI_PIPELINE_ID}`;
        log(`backend-green: backend ${fp} already green, the backend jobs end early`);
      } else if (r.status === 404) {
        log(`backend-green: no green record for backend ${fp}, the backend jobs run in full`);
      } else {
        log(`WARNING backend-green: record query answered ${describe(r)}, the backend jobs run in full (${fp})`);
      }
    }
    writeFileSync(args[0], `BACKEND_FP=${fp}\nBACKEND_COVERED=${covered}\n`);
    return 0;
  }

  if ((await request(fetchFn, 'GET', url, env)).status === 200) {
    log(`backend-green: record for backend ${fp} exists`);
    return 0;
  }
  const body = `${env.CI_COMMIT_SHA ?? ''} ${env.CI_PIPELINE_URL ?? ''}\n`;
  let put;
  for (let attempt = 1; attempt <= PUT_ATTEMPTS; attempt++) {
    put = await request(fetchFn, 'PUT', url, env, body);
    if (put.status >= 200 && put.status < 300) {
      log(`backend-green: record for backend ${fp} written`);
      return 0;
    }
    if (put.status !== 0 && put.status < 500) break;
    if (attempt < PUT_ATTEMPTS) await wait(RETRY_MS);
  }
  const check = await request(fetchFn, 'GET', url, env);
  if (check.status === 200) {
    log(`backend-green: record for backend ${fp} exists (upload answered ${describe(put)})`);
    return 0;
  }
  if (put.status === 401 || put.status === 403) {
    log(`backend-green: package registry not reachable or disabled for the job token (${describe(put)}), no record for ${fp}`);
  } else {
    log(`backend-green: upload failed (${describe(put)}), no record for ${fp}`);
  }
  return 1;
}

if (process.argv[1] && fileURLToPath(import.meta.url) === process.argv[1]) {
  process.exitCode = await run(process.argv[2], process.argv.slice(3), { env: process.env });
}
