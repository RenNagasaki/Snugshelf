#!/usr/bin/env node
// Release-Sperre: bricht mit exit 1 ab, solange sourceUrl oder das Quellarchiv von jellyfin-ffmpeg nicht öffentlich
// erreichbar sind (tools/licenses/release-sources.mjs). `license:check` ruft es nur in Tag-Pipelines auf.
import { resolve } from 'node:path';
import { readFfmpegVersion } from './licenses/jellyfin-ffmpeg.mjs';
import { checkReleaseSources } from './licenses/release-sources.mjs';

const root = resolve(import.meta.dirname, '..');
const { ok, lines } = await checkReleaseSources({ root, version: readFfmpegVersion(root) });
for (const line of lines) console.log(line);
if (!ok) {
  console.log('Release blocked: publish the mirror and the jellyfin-ffmpeg source release first (DEPLOYMENT „Veröffentlichung“).');
  process.exit(1);
}
