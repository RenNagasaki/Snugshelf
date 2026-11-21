#!/usr/bin/env node
// CI-Job `ffmpeg:source:github` (nur von Hand, Standardbranch): kopiert das Quellarchiv von jellyfin-ffmpeg aus dem
// Generic Package `jellyfin-ffmpeg-source/<version>` dieses Projekts als Release `jellyfin-ffmpeg-<version>` an den
// GitHub-Mirror (GPLv3 §6). Nichts wird neu erzeugt (pinned=no-Stände wären sonst andere), nichts gelöscht.
// Wiederholbar: Release anlegen, falls es fehlt, nur fehlende Assets hochladen, gleiche überspringen.
//
//   node tools/publish-ffmpeg-source-github.mjs <owner>/<repo>
//
// Umgebung: CI_API_V4_URL, CI_PROJECT_ID, CI_JOB_TOKEN (Package lesen), GITHUB_PAT (Contents: write, wird nie
// ausgegeben). Der Release-Tag entsteht auf `main` des Mirrors, also erst nach dem ersten `mirror:github`.
import { createWriteStream, mkdirSync, openAsBlob, readFileSync, statSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { Readable } from 'node:stream';
import { pipeline } from 'node:stream/promises';
import { ffmpegTag, fileSha256, readFfmpegVersion, UPSTREAM_REPO } from './licenses/jellyfin-ffmpeg.mjs';
import { assetAction, packageFiles, parseChecksum, releaseBody, releaseTag } from './licenses/ffmpeg-source-release.mjs';

const repo = process.argv[2] ?? '';
if (!/^[\w.-]+\/[\w.-]+$/.test(repo)) {
  console.error('usage: publish-ffmpeg-source-github.mjs <owner>/<repo>');
  process.exit(2);
}
for (const name of ['CI_API_V4_URL', 'CI_PROJECT_ID', 'CI_JOB_TOKEN', 'GITHUB_PAT']) {
  if (!process.env[name]) {
    console.error(`${name} is not set`);
    process.exit(2);
  }
}

const root = resolve(import.meta.dirname, '..');
const version = readFfmpegVersion(root);
const tag = releaseTag(version);
const files = packageFiles(version);
const workDir = join(root, 'ffmpeg-source');
mkdirSync(workDir, { recursive: true });

const sha256 = fileSha256;

async function download(name) {
  const url = `${process.env.CI_API_V4_URL}/projects/${process.env.CI_PROJECT_ID}/packages/generic/jellyfin-ffmpeg-source/${version}/${name}`;
  const response = await fetch(url, { headers: { 'JOB-TOKEN': process.env.CI_JOB_TOKEN } });
  if (response.status !== 200) {
    throw new Error(`generic package ${name}: HTTP ${response.status} (run ffmpeg:source for ${version} first)`);
  }
  const target = join(workDir, name);
  await pipeline(Readable.fromWeb(response.body), createWriteStream(target));
  return target;
}

const githubHeaders = {
  authorization: `Bearer ${process.env.GITHUB_PAT}`,
  accept: 'application/vnd.github+json',
  'x-github-api-version': '2022-11-28',
  'user-agent': 'snugshelf-ci',
};

async function github(method, url, body) {
  const init = { method, headers: { ...githubHeaders } };
  if (body !== undefined) {
    init.headers['content-type'] = 'application/json';
    init.body = JSON.stringify(body);
  }
  const response = await fetch(url, init);
  const text = await response.text();
  return { status: response.status, json: text ? JSON.parse(text) : null, text };
}

function fail(what, result) {
  throw new Error(`${what}: HTTP ${result.status} ${result.json?.message ?? result.text.slice(0, 200)}`);
}

// 1. Package laden und prüfen
const archivePath = await download(files.archive);
const checksumPath = await download(files.checksum);
const expected = parseChecksum(readFileSync(checksumPath, 'utf8'), files.archive);
const actual = await sha256(archivePath);
if (actual !== expected) throw new Error(`sha256 mismatch: package ${actual}, .sha256 says ${expected}`);
console.log(`package ${version}: ${files.archive} ${statSync(archivePath).size} bytes, sha256 ${actual} (matches)`);

// 2. Release holen oder anlegen
const api = `https://api.github.com/repos/${repo}`;
let release = await github('GET', `${api}/releases/tags/${tag}`);
if (release.status === 404) {
  release = await github('POST', `${api}/releases`, {
    tag_name: tag,
    target_commitish: 'main',
    name: `jellyfin-ffmpeg ${version} (source)`,
    body: releaseBody(version, actual, `${UPSTREAM_REPO}/tree/${ffmpegTag(version)}`),
    draft: false,
    prerelease: false,
    make_latest: 'false',
  });
  if (release.status !== 201) fail(`create release ${tag}`, release);
  console.log(`release ${tag} created: ${release.json.html_url}`);
} else if (release.status === 200) {
  console.log(`release ${tag} exists: ${release.json.html_url}`);
} else {
  fail(`read release ${tag}`, release);
}

// 3. Assets: fehlende hochladen, gleiche überspringen, abweichende melden (nie ersetzen)
const assets = await github('GET', `${api}/releases/${release.json.id}/assets?per_page=100`);
if (assets.status !== 200) fail('list assets', assets);
for (const [name, path] of [[files.archive, archivePath], [files.checksum, checksumPath]]) {
  const local = { name, size: statSync(path).size, sha256: name === files.archive ? actual : await sha256(path) };
  const existing = assets.json.find((asset) => asset.name === name);
  if (assetAction(existing, local) === 'skip') {
    console.log(`asset ${name}: already there (${local.size} bytes), skipped`);
    continue;
  }
  const uploadUrl = `https://uploads.github.com/repos/${repo}/releases/${release.json.id}/assets?name=${encodeURIComponent(name)}`;
  const response = await fetch(uploadUrl, {
    method: 'POST',
    headers: { ...githubHeaders, 'content-type': 'application/octet-stream' },
    body: await openAsBlob(path),
  });
  const text = await response.text();
  if (response.status !== 201) fail(`upload ${name}`, { status: response.status, json: null, text });
  console.log(`asset ${name}: uploaded (${local.size} bytes)`);
}
console.log(`done: https://github.com/${repo}/releases/tag/${tag}`);
