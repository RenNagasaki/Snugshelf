// Gemeinsame Angaben zu jellyfin-ffmpeg für tools/check-licenses.mjs (Link der „Über“-Seite) und
// tools/fetch-jellyfin-ffmpeg-source.mjs (Quellarchiv, GPLv3 §6). Einzige Stelle der Version bleibt
// tools/install-jellyfin-ffmpeg.sh, beide lesen sie hierüber.
import { createHash } from 'node:crypto';
import { createReadStream, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { pipeline } from 'node:stream/promises';

/** sha256 einer Datei als Hex, gestreamt (Quellarchiv ~200 MiB). */
export async function fileSha256(file) {
  const hash = createHash('sha256');
  await pipeline(createReadStream(file), hash);
  return hash.digest('hex');
}

export const UPSTREAM_REPO = 'https://github.com/jellyfin/jellyfin-ffmpeg';

/** Paketversion aus tools/install-jellyfin-ffmpeg.sh, z. B. `8.1.3-2-noble`. */
export function readFfmpegVersion(root) {
  const script = readFileSync(join(root, 'tools/install-jellyfin-ffmpeg.sh'), 'utf8');
  const version = /JELLYFIN_FFMPEG_VERSION:-([^}"]+)/.exec(script)?.[1];
  if (!version) throw new Error('JELLYFIN_FFMPEG_VERSION not found in tools/install-jellyfin-ffmpeg.sh');
  return version;
}

/** Quell-Tag upstream: `8.1.3-2-noble` → `v8.1.3-2`. */
export function ffmpegTag(version) {
  return `v${version.replace(/-noble$/, '')}`;
}

/**
 * Link auf die Quelle für THIRD-PARTY-NOTICES.md und third-party-programs.json. Standard ist der Tag upstream.
 * `SNUGSHELF_FFMPEG_SOURCE_URL` ersetzt ihn (z. B. das Quellarchiv am GitHub-Mirror), Platzhalter `{version}`
 * und `{tag}` werden eingesetzt, damit die Variable einen Versionssprung übersteht.
 */
export function ffmpegSourceUrl(version, env = process.env) {
  const tag = ffmpegTag(version);
  const custom = env.SNUGSHELF_FFMPEG_SOURCE_URL?.trim();
  if (!custom) return `${UPSTREAM_REPO}/tree/${tag}`;
  return custom.replaceAll('{version}', version).replaceAll('{tag}', tag);
}

const FETCH_WORDS = /\b(wget|curl|git\s+(clone|fetch|submodule)|git-sync-deps)\b/;

/**
 * Offizielle Spiegel für Git-Quellen, deren Host aus dem Netz der Referenz-CI nicht erreichbar ist
 * (code.videolan.org lehnt 80/443 ab, Stand 2026-11-21). Gespiegelt wird nur der Klon; das MANIFEST behält die
 * URL aus `docker-build.sh` und nennt den Spiegel in `fetched_from`. Nur Git, nur Refs, die dort Tags sind.
 */
export const GIT_MIRRORS = new Map([
  ['https://code.videolan.org/videolan/dav1d.git', 'https://github.com/videolan/dav1d.git'],
]);

/** URL, von der geklont wird: der Spiegel aus `GIT_MIRRORS`, sonst die URL selbst. */
export function gitFetchUrl(url) {
  return GIT_MIRRORS.get(url) ?? url;
}

/**
 * Liest aus `docker-build.sh` des Tags, was der Paketbau zusätzlich herunterlädt. Erkennt `git clone`,
 * `wget <url> -O <datei>`, `wget -q -O - <url> | git apply` (Patch auf den zuletzt geklonten Baum) und
 * `./utils/git-sync-deps` (shaderc). Variablen (`name="wert"`) werden eingesetzt. Jede andere Zeile mit einem
 * Download-Befehl und jede offene Variable in einer URL bricht ab: ein neuer Download im Upstream-Skript darf
 * nicht still im Archiv fehlen.
 * @returns {{kind: 'git'|'file'|'patch', name: string, url: string, ref?: string, recursive?: boolean,
 *   syncDeps?: boolean, file?: string, target?: string, line: number}[]}
 */
export function parseBuildSources(text) {
  const vars = new Map();
  const sources = [];
  let lastClone = null;
  // Werte roh speichern und erst beim Gebrauch einsetzen: Zuweisungen wie CMAKE_TOOLCHAIN_OPT nennen Variablen der
  // Bauumgebung (SOURCE_DIR), die nur dann stören dürfen, wenn eine URL sie braucht.
  const expand = (s, line, depth = 0) =>
    s.replace(/\$\{([A-Za-z_][A-Za-z0-9_]*)\}|\$([A-Za-z_][A-Za-z0-9_]*)/g, (whole, a, b) => {
      const name = a ?? b;
      if (!vars.has(name) || depth > 8) throw new Error(`docker-build.sh:${line}: unknown variable ${whole}`);
      return expand(vars.get(name), line, depth + 1);
    });

  text.split('\n').forEach((raw, i) => {
    const line = i + 1;
    const code = raw.replace(/^\s*#.*$/, '').trim();
    if (code === '') return;

    const assign = /^([A-Za-z_][A-Za-z0-9_]*)=(?:"([^"]*)"|([^\s"'`$()]*))$/.exec(code);
    if (assign) {
      vars.set(assign[1], assign[2] ?? assign[3]);
      return;
    }
    if (!FETCH_WORDS.test(code)) return;

    let m;
    if ((m = /^git clone\s+(.+)$/.exec(code))) {
      const tokens = expand(m[1], line).split(/\s+/);
      const entry = { kind: 'git', line, recursive: false, syncDeps: false };
      const rest = [];
      for (let t = 0; t < tokens.length; t++) {
        if (tokens[t] === '-b' || tokens[t] === '--branch') entry.ref = tokens[++t];
        else if (tokens[t] === '--recursive' || tokens[t] === '--recurse-submodules') entry.recursive = true;
        else if (tokens[t].startsWith('--depth')) continue;
        else if (tokens[t].startsWith('-')) throw new Error(`docker-build.sh:${line}: unsupported git clone option ${tokens[t]}`);
        else rest.push(tokens[t]);
      }
      if (rest.length < 1 || rest.length > 2) throw new Error(`docker-build.sh:${line}: cannot parse git clone`);
      entry.url = rest[0];
      entry.name = rest[1] ?? rest[0].replace(/\/+$/, '').split('/').pop().replace(/\.git$/, '');
      sources.push(entry);
      lastClone = entry;
    } else if ((m = /^wget\s+-q\s+-O\s+-\s+(\S+)\s*\|\s*git apply$/.exec(code))) {
      if (!lastClone) throw new Error(`docker-build.sh:${line}: patch before any git clone`);
      const url = expand(m[1], line);
      sources.push({ kind: 'patch', line, url, target: lastClone.name, name: `${lastClone.name}-${url.split('/').pop()}` });
    } else if ((m = /^wget\s+(\S+)\s+-O\s+(\S+)$/.exec(code))) {
      const url = expand(m[1], line);
      sources.push({ kind: 'file', line, url, file: expand(m[2], line), name: url.split('/').pop() });
    } else if (code === './utils/git-sync-deps') {
      if (!lastClone) throw new Error(`docker-build.sh:${line}: git-sync-deps before any git clone`);
      lastClone.syncDeps = true;
    } else {
      throw new Error(`docker-build.sh:${line}: unrecognised download command: ${code}`);
    }
  });
  for (const s of sources) {
    if (!/^https:\/\//.test(s.url)) throw new Error(`docker-build.sh:${s.line}: not an https URL: ${s.url}`);
  }
  return sources;
}
