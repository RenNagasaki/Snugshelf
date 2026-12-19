// node --test tools/licenses/ (verify.js, CI-Job license:check)
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { assetAction, packageFiles, parseChecksum, releaseBody, releaseTag } from './ffmpeg-source-release.mjs';

const version = '8.1.3-2-noble';
const sha = 'a'.repeat(64);
const local = { name: 'jellyfin-ffmpeg-8.1.3-2-noble-source.tar.xz', size: 211595964, sha256: sha };

test('one release per ffmpeg version, files named like the generic package', () => {
  assert.equal(releaseTag(version), 'jellyfin-ffmpeg-8.1.3-2-noble');
  assert.deepEqual(packageFiles(version), {
    archive: 'jellyfin-ffmpeg-8.1.3-2-noble-source.tar.xz',
    checksum: 'jellyfin-ffmpeg-8.1.3-2-noble-source.tar.xz.sha256',
  });
});

test('checksum file must name the archive', () => {
  assert.equal(parseChecksum(`${sha}  ${local.name}\n`, local.name), sha);
  assert.throws(() => parseChecksum(`${sha}  other.tar.xz\n`, local.name), /expected/);
  assert.throws(() => parseChecksum('nonsense', local.name), /checksum file/);
});

test('uploads missing assets and skips identical ones', () => {
  assert.equal(assetAction(undefined, local), 'upload');
  assert.equal(assetAction({ name: local.name, size: local.size, state: 'uploaded', digest: `sha256:${sha}` }, local), 'skip');
  assert.equal(assetAction({ name: local.name, size: local.size, state: 'uploaded', digest: null }, local), 'skip');
});

test('never replaces a differing or half uploaded asset', () => {
  assert.throws(() => assetAction({ name: local.name, size: 1, state: 'uploaded' }, local), /nothing replaced/);
  assert.throws(() => assetAction({ name: local.name, size: local.size, digest: `sha256:${'b'.repeat(64)}` }, local), /nothing replaced/);
  assert.throws(() => assetAction({ name: local.name, size: 0, state: 'starter' }, local), /failed upload/);
});

test('release text names contents, manifest, checksum and the pinned=no gap', () => {
  const body = releaseBody(version, sha, 'https://github.com/jellyfin/jellyfin-ffmpeg/tree/v8.1.3-2');
  for (const part of ['MANIFEST.tsv', sha, 'pinned=no', 'intel-vaapi-driver', 'jellyfin-ffmpeg-8.1.3-2-noble-source.tar.xz', 'v8.1.3-2']) {
    assert.ok(body.includes(part), part);
  }
});
