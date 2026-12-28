// node --test tools/verify/ (verify.js, CI job license:check): the check smoke:image runs against the started image.
import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { readFileSync } from 'node:fs';
import { createServer } from 'node:http';
import { dirname, join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { isPackageVersion, smokeProblems } from '../ci/smoke-addons.mjs';

const script = join(dirname(fileURLToPath(import.meta.url)), '..', 'ci', 'smoke-addons.mjs');
const EXPECTED = 'movies=snugshelf.video, shows=snugshelf.video, clips=snugshelf.video, youtube=null';

const addon = (over) => ({ id: 'snugshelf.video', version: '0.1.0-edge.7', status: 'loaded', reason: null, firstParty: true, ...over });
const type = (name, addonId = 'snugshelf.video') => ({ name, addonId });
const types = [type('movies'), type('shows'), type('clips'), type('youtube', null)];
const state = (over) => ({ serverVersion: '0.1.0-edge.7', addons: [addon()], types, ...over });

test('a loaded first-party addon in the server version with its types in order has no problem', () => {
  assert.deepEqual(smokeProblems(state()), []);
});

test('an image without the package reports the missing addon and the missing types', () => {
  assert.deepEqual(smokeProblems(state({ addons: [], types: [type('youtube', null)] })), [
    'snugshelf.video is not in GET /addons (empty list)',
    `GET /library-types lists youtube=null, expected ${EXPECTED}`,
  ]);
});

test('a failed addon, a missing first-party mark and another version are each reported', () => {
  assert.deepEqual(smokeProblems(state({ addons: [addon({ status: 'failed', reason: 'boom', firstParty: false, version: '0.1.0-edge.6' })] })), [
    'snugshelf.video is failed, not loaded: boom',
    'snugshelf.video is not marked as first-party',
    'snugshelf.video has version 0.1.0-edge.6, the server 0.1.0-edge.7',
  ]);
});

test('another order and a type without its addon id are reported', () => {
  const [movies, shows, clips, youtube] = types;
  assert.deepEqual(smokeProblems(state({ types: [youtube, movies, shows, clips] })),
    [`GET /library-types lists youtube=null, movies=snugshelf.video, shows=snugshelf.video, clips=snugshelf.video, expected ${EXPECTED}`]);
  assert.equal(smokeProblems(state({ types: [type('movies', null), shows, clips, youtube] })).length, 1);
});

test('only dev and local versions carry the content suffix', () => {
  assert.equal(isPackageVersion('0.0.0-local.c0a1b2c3d', '0.0.0-local'), true);
  assert.equal(isPackageVersion('0.1.0-dev.c0a1b2c3', '0.1.0-dev'), false);
  assert.equal(isPackageVersion('0.1.0-dev', '0.1.0-dev'), false);
  assert.equal(isPackageVersion('1.2.3.c0a1b2c3d', '1.2.3'), false);
  assert.equal(isPackageVersion('1.2.3', '1.2.3'), true);
});

/** Runs the script from stdin like the CI job, against a server with these answers. */
async function runFromStdin(answers) {
  const seen = [];
  const server = createServer(async (request, response) => {
    let body = '';
    for await (const chunk of request) body += chunk;
    seen.push({ call: `${request.method} ${request.url}`, authorization: request.headers.authorization, body });
    const answer = answers[request.url];
    response.writeHead(answer ? 200 : 404, { 'content-type': 'application/json' });
    response.end(JSON.stringify(answer ?? { code: 'not_found' }));
  });
  await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
  try {
    const child = spawn(process.execPath, ['--input-type=module', '-', `http://127.0.0.1:${server.address().port}/`, 'admin'],
      { env: { ...process.env, SMOKE_ADMIN_PASSWORD: 'pw' } });
    let output = '';
    child.stdout.on('data', (chunk) => { output += chunk; });
    child.stderr.on('data', (chunk) => { output += chunk; });
    child.stdin.end(readFileSync(script));
    const code = await new Promise((resolve) => child.on('close', resolve));
    return { code, output, seen };
  } finally {
    server.close();
  }
}

const api = (over) => ({
  '/api/v1/auth/login': { accessToken: 'token-1' },
  '/api/v1/system/info': { version: '0.1.0-edge.7' },
  '/api/v1/addons': { addons: [addon()] },
  '/api/v1/library-types': { types },
  ...over,
});

test('from stdin it signs in, asks with the token and exits 0', async () => {
  const { code, output, seen } = await runFromStdin(api());
  assert.equal(code, 0, output);
  const login = JSON.parse(seen[0].body);
  assert.deepEqual([login.username, login.password], ['admin', 'pw']);
  assert.deepEqual(seen.map((s) => [s.call, s.authorization]), [
    ['POST /api/v1/auth/login', undefined],
    ['GET /api/v1/system/info', undefined],
    ['GET /api/v1/addons', 'Bearer token-1'],
    ['GET /api/v1/library-types', 'Bearer token-1'],
  ]);
});

test('from stdin a missing addon and an endpoint error exit with 1', async () => {
  const missing = await runFromStdin(api({ '/api/v1/addons': { addons: [] } }));
  assert.equal(missing.code, 1);
  assert.match(missing.output, /ERROR: snugshelf\.video is not in GET \/addons \(empty list\)/);
  const broken = await runFromStdin(api({ '/api/v1/library-types': undefined }));
  assert.equal(broken.code, 1);
  assert.match(broken.output, /library-types answered 404/);
});
