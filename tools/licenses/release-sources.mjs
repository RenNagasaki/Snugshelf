// Release-Sperre (DEPLOYMENT „Veröffentlichung“): Ein Release-Tag darf erst gebaut werden, wenn beide Quell-Links,
// die das Image ausliefert, für Dritte erreichbar sind: `sourceUrl` (AGPL §13) und das Quellarchiv von jellyfin-ffmpeg
// (GPLv3 §6). CLI: tools/check-release-sources.mjs, aufgerufen von `license:check` in Tag-Pipelines.
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { ffmpegSourceUrl } from './jellyfin-ffmpeg.mjs';

export const SERVER_CSPROJ = 'src/Snugshelf.Server/Snugshelf.Server.csproj';

/** Standard von `SnugshelfSourceUrl` aus dem csproj (dieselbe Zeile liest `build:image`). */
export function defaultSourceUrl(csprojText) {
  const url = /<SnugshelfSourceUrl[^>]*>([^<]+)<\/SnugshelfSourceUrl>/.exec(csprojText)?.[1]?.trim();
  if (!url) throw new Error(`SnugshelfSourceUrl not found in ${SERVER_CSPROJ}`);
  return url;
}

/**
 * Basis des Quell-Links: `SNUGSHELF_SOURCE_URL` oder der Standard aus dem csproj. `build:image` hängt bei Tags
 * `/tree/<tag>` an. Geprüft wird die Basis: Den Tag schiebt erst `mirror-to-github` nach GitHub, und das läuft nach
 * `license:check`.
 */
export function sourceBaseUrl(root, env = process.env) {
  const custom = env.SNUGSHELF_SOURCE_URL?.trim();
  return (custom || defaultSourceUrl(readFileSync(join(root, SERVER_CSPROJ), 'utf8'))).replace(/\/+$/, '');
}

/**
 * Prüft beide Links ohne Anmeldung (keine Header außer User-Agent). Ohne `SNUGSHELF_FFMPEG_SOURCE_URL` zeigt die
 * „Über“-Seite nur auf den Tag upstream, das ist nicht die ganze Corresponding Source: Fehler.
 * @param {{ root: string, version: string, env?: Record<string, string|undefined>, fetchImpl?: typeof fetch }} options
 * @returns {Promise<{ ok: boolean, lines: string[] }>}
 */
export async function checkReleaseSources({ root, version, env = process.env, fetchImpl = fetch }) {
  const lines = [];
  let ok = true;
  const targets = [['sourceUrl (AGPL §13)', sourceBaseUrl(root, env)]];
  if (env.SNUGSHELF_FFMPEG_SOURCE_URL?.trim()) {
    targets.push(['jellyfin-ffmpeg source (GPLv3 §6)', ffmpegSourceUrl(version, env)]);
  } else {
    lines.push('ERROR jellyfin-ffmpeg source (GPLv3 §6): SNUGSHELF_FFMPEG_SOURCE_URL is not set');
    ok = false;
  }
  for (const [label, url] of targets) {
    if (/[{}]/.test(url)) {
      lines.push(`ERROR ${label}: unresolved placeholder in ${url}`);
      ok = false;
      continue;
    }
    let status;
    try {
      const response = await fetchImpl(url, { redirect: 'follow', headers: { 'user-agent': 'snugshelf-release-check' } });
      status = response.status;
      await response.body?.cancel();
    } catch (error) {
      status = `request failed (${error.message})`;
    }
    if (status === 200) {
      lines.push(`ok    ${label}: ${url}`);
    } else {
      lines.push(`ERROR ${label}: ${url} → ${status} (must be publicly reachable with 200, no token)`);
      ok = false;
    }
  }
  return { ok, lines };
}
