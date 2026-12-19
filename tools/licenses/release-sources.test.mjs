// node --test tools/licenses/ (verify.js, CI-Job license:check)
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { test } from 'node:test';
import { checkReleaseSources, defaultSourceUrl, SERVER_CSPROJ, sourceBaseUrl } from './release-sources.mjs';

const root = resolve(import.meta.dirname, '../..');
const version = '8.1.3-2-noble';
const ffmpegUrl = 'https://github.com/RenNagasaki/Snugshelf/releases/tag/jellyfin-ffmpeg-{version}';

function fakeFetch(statusByUrl) {
  const calls = [];
  const impl = async (url, init) => {
    calls.push({ url, init });
    const status = statusByUrl[url];
    if (status instanceof Error) throw status;
    return { status: status ?? 404, body: null };
  };
  return { impl, calls };
}

test('the default source url is the public mirror from the csproj', () => {
  assert.equal(defaultSourceUrl(readFileSync(resolve(root, SERVER_CSPROJ), 'utf8')), 'https://github.com/RenNagasaki/Snugshelf');
  assert.equal(sourceBaseUrl(root, {}), 'https://github.com/RenNagasaki/Snugshelf');
  assert.equal(sourceBaseUrl(root, { SNUGSHELF_SOURCE_URL: ' https://example.org/fork/ ' }), 'https://example.org/fork');
  assert.throws(() => defaultSourceUrl('<Project />'), /SnugshelfSourceUrl not found/);
});

test('passes when both links answer 200 without credentials', async () => {
  const { impl, calls } = fakeFetch({
    'https://github.com/RenNagasaki/Snugshelf': 200,
    'https://github.com/RenNagasaki/Snugshelf/releases/tag/jellyfin-ffmpeg-8.1.3-2-noble': 200,
  });
  const result = await checkReleaseSources({ root, version, env: { SNUGSHELF_FFMPEG_SOURCE_URL: ffmpegUrl }, fetchImpl: impl });
  assert.equal(result.ok, true, result.lines.join('\n'));
  assert.equal(calls.length, 2);
  for (const { init } of calls) assert.deepEqual(Object.keys(init.headers), ['user-agent']);
});

test('fails while the mirror is private (404) or unreachable', async () => {
  const { impl } = fakeFetch({
    'https://github.com/RenNagasaki/Snugshelf': 404,
    'https://github.com/RenNagasaki/Snugshelf/releases/tag/jellyfin-ffmpeg-8.1.3-2-noble': new Error('ECONNRESET'),
  });
  const result = await checkReleaseSources({ root, version, env: { SNUGSHELF_FFMPEG_SOURCE_URL: ffmpegUrl }, fetchImpl: impl });
  assert.equal(result.ok, false);
  assert.match(result.lines.join('\n'), /Snugshelf → 404/);
  assert.match(result.lines.join('\n'), /request failed \(ECONNRESET\)/);
});

test('fails without SNUGSHELF_FFMPEG_SOURCE_URL, the upstream tag alone is not the corresponding source', async () => {
  const { impl, calls } = fakeFetch({ 'https://github.com/RenNagasaki/Snugshelf': 200 });
  const result = await checkReleaseSources({ root, version, env: {}, fetchImpl: impl });
  assert.equal(result.ok, false);
  assert.match(result.lines.join('\n'), /SNUGSHELF_FFMPEG_SOURCE_URL is not set/);
  assert.equal(calls.length, 1);
});

test('fails on an unknown placeholder instead of requesting it', async () => {
  const { impl, calls } = fakeFetch({ 'https://github.com/RenNagasaki/Snugshelf': 200 });
  const env = { SNUGSHELF_FFMPEG_SOURCE_URL: 'https://example.org/{release}' };
  const result = await checkReleaseSources({ root, version, env, fetchImpl: impl });
  assert.equal(result.ok, false);
  assert.match(result.lines.join('\n'), /unresolved placeholder/);
  assert.equal(calls.length, 1);
});
