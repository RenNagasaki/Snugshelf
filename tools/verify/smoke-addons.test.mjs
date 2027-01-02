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
const EXPECTED = 'movies=snugshelf.video, shows=snugshelf.video, clips=snugshelf.video, youtube=snugshelf.youtube';

const addon = (id, over) => ({ id, version: '0.1.0-edge.7', status: 'loaded', reason: null, firstParty: true, ...over });
const arr = (over) => addon('snugshelf.arr', over);
const nfo = (over) => addon('snugshelf.nfo', over);
const plex = (over) => addon('snugshelf.plex', over);
const tmdb = (over) => addon('snugshelf.tmdb', over);
const video = (over) => addon('snugshelf.video', over);
const youtube = (over) => addon('snugshelf.youtube', over);
const type = (name, addonId = 'snugshelf.video') => ({ name, addonId });
const types = [type('movies'), type('shows'), type('clips'), type('youtube', 'snugshelf.youtube')];
const state = (over) => ({ serverVersion: '0.1.0-edge.7', addons: [arr(), nfo(), plex(), tmdb(), video(), youtube()], types, ...over });

test('all six first-party addons loaded in the server version with their types in order have no problem', () => {
  assert.deepEqual(smokeProblems(state()), []);
});

test('an image without any package reports every missing addon and the missing types', () => {
  assert.deepEqual(smokeProblems(state({ addons: [], types: [] })), [
    'snugshelf.arr is not in GET /addons (empty list)',
    'snugshelf.nfo is not in GET /addons (empty list)',
    'snugshelf.plex is not in GET /addons (empty list)',
    'snugshelf.tmdb is not in GET /addons (empty list)',
    'snugshelf.video is not in GET /addons (empty list)',
    'snugshelf.youtube is not in GET /addons (empty list)',
    `GET /library-types lists nothing, expected ${EXPECTED}`,
  ]);
});

test('an image without one package names only that addon and the types without its own', () => {
  assert.deepEqual(smokeProblems(state({ addons: [arr(), nfo(), plex(), tmdb(), video()], types: types.slice(0, 3) })), [
    'snugshelf.youtube is not in GET /addons (snugshelf.arr, snugshelf.nfo, snugshelf.plex, snugshelf.tmdb, snugshelf.video)',
    `GET /library-types lists movies=snugshelf.video, shows=snugshelf.video, clips=snugshelf.video, expected ${EXPECTED}`,
  ]);
  assert.deepEqual(smokeProblems(state({ addons: [arr(), nfo(), plex(), tmdb(), youtube()], types: types.slice(3) })), [
    'snugshelf.video is not in GET /addons (snugshelf.arr, snugshelf.nfo, snugshelf.plex, snugshelf.tmdb, snugshelf.youtube)',
    `GET /library-types lists youtube=snugshelf.youtube, expected ${EXPECTED}`,
  ]);
});

test('a missing addon without library types is the only problem', () => {
  assert.deepEqual(smokeProblems(state({ addons: [nfo(), plex(), tmdb(), video(), youtube()] })),
    ['snugshelf.arr is not in GET /addons (snugshelf.nfo, snugshelf.plex, snugshelf.tmdb, snugshelf.video, snugshelf.youtube)']);
  assert.deepEqual(smokeProblems(state({ addons: [arr(), nfo(), plex(), video(), youtube()] })),
    ['snugshelf.tmdb is not in GET /addons (snugshelf.arr, snugshelf.nfo, snugshelf.plex, snugshelf.video, snugshelf.youtube)']);
  assert.deepEqual(smokeProblems(state({ addons: [arr(), plex(), tmdb(), video(), youtube()] })),
    ['snugshelf.nfo is not in GET /addons (snugshelf.arr, snugshelf.plex, snugshelf.tmdb, snugshelf.video, snugshelf.youtube)']);
  assert.deepEqual(smokeProblems(state({ addons: [arr(), nfo(), tmdb(), video(), youtube()] })),
    ['snugshelf.plex is not in GET /addons (snugshelf.arr, snugshelf.nfo, snugshelf.tmdb, snugshelf.video, snugshelf.youtube)']);
});

test('a failed addon, a missing first-party mark and another version are each reported for the addon they belong to', () => {
  const broken = { status: 'failed', reason: 'boom', firstParty: false, version: '0.1.0-edge.6' };
  const problemsOf = (id) => [
    `${id} is failed, not loaded: boom`,
    `${id} is not marked as first-party`,
    `${id} has version 0.1.0-edge.6, the server 0.1.0-edge.7`,
  ];
  for (const id of ['snugshelf.arr', 'snugshelf.nfo', 'snugshelf.plex', 'snugshelf.tmdb', 'snugshelf.video', 'snugshelf.youtube']) {
    const addons = state().addons.map((a) => (a.id === id ? { ...a, ...broken } : a));
    assert.deepEqual(smokeProblems(state({ addons })), problemsOf(id));
  }
});

test('another order and a type without its addon id are reported', () => {
  const [movies, shows, clips, videos] = types;
  assert.deepEqual(smokeProblems(state({ types: [videos, movies, shows, clips] })),
    [`GET /library-types lists youtube=snugshelf.youtube, movies=snugshelf.video, shows=snugshelf.video, clips=snugshelf.video, expected ${EXPECTED}`]);
  assert.deepEqual(smokeProblems(state({ types: [movies, shows, clips, type('youtube', null)] })),
    [`GET /library-types lists movies=snugshelf.video, shows=snugshelf.video, clips=snugshelf.video, youtube=null, expected ${EXPECTED}`]);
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
  '/api/v1/addons': { addons: [arr(), nfo(), plex(), tmdb(), video(), youtube()] },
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
  const missing = await runFromStdin(api({ '/api/v1/addons': { addons: [arr(), nfo(), plex(), video(), youtube()] } }));
  assert.equal(missing.code, 1);
  assert.match(missing.output, /ERROR: snugshelf\.tmdb is not in GET \/addons \(snugshelf\.arr, snugshelf\.nfo, snugshelf\.plex, snugshelf\.video, snugshelf\.youtube\)/);
  const broken = await runFromStdin(api({ '/api/v1/library-types': undefined }));
  assert.equal(broken.code, 1);
  assert.match(broken.output, /library-types answered 404/);
});
