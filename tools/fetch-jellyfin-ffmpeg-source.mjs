// Quellarchiv für das gebündelte jellyfin-ffmpeg (GPLv3 §6, DEPLOYMENT „GPL-Pflichten“): der Quell-Tag upstream und
// alles, was dessen docker-build.sh beim Paketbau herunterlädt (Bibliotheken, Treiber, Patches; landet im .deb unter
// /usr/lib/jellyfin-ffmpeg/lib). Beide Architekturen des Images, Version aus tools/install-jellyfin-ffmpeg.sh.
// Ergebnis: <ausgabe>/jellyfin-ffmpeg-<version>-source.tar.xz, daneben .sha256 und version.txt. Im Archiv MANIFEST.tsv
// (Art, Name, URL, Ref, aufgelöster Commit bzw. sha256, gepinnt ja/nein, geholt von) und README.md. Git-Quellen
// auf unerreichbaren Hosts kommen vom offiziellen Spiegel (`GIT_MIRRORS`), nur mit Tag.
// Braucht git, curl, tar, xz und python3 (shaderc: utils/git-sync-deps). Ein Ref, der kein Tag ist (Branch oder ohne
// -b), wird mit dem aktuellen Commit archiviert und als `pinned=no` markiert: der Stand im Paket kann davon abweichen.
// Aufruf: node tools/fetch-jellyfin-ffmpeg-source.mjs [Ausgabeordner, Standard ffmpeg-source] [--list]
//   --list lädt nur den Tag und zeigt, was geholt würde.
import { spawnSync } from 'node:child_process';
import { createHash } from 'node:crypto';
import { cpus } from 'node:os';
import { createReadStream, mkdirSync, rmSync, writeFileSync } from 'node:fs';
import { basename, join, resolve } from 'node:path';
import { UPSTREAM_REPO, ffmpegTag, gitFetchUrl, parseBuildSources, readFfmpegVersion } from './licenses/jellyfin-ffmpeg.mjs';

const root = resolve(import.meta.dirname, '..');
const args = process.argv.slice(2);
const listOnly = args.includes('--list');
const outDir = resolve(args.find((a) => !a.startsWith('--')) ?? join(root, 'ffmpeg-source'));

function run(cmd, cmdArgs, opts = {}) {
  const r = spawnSync(cmd, cmdArgs, { encoding: 'utf8', maxBuffer: 64 * 1024 * 1024, ...opts });
  if (r.error) throw r.error;
  if (r.status !== 0) {
    process.stderr.write(r.stdout ?? '');
    process.stderr.write(r.stderr ?? '');
    throw new Error(`${cmd} ${cmdArgs.join(' ')} failed (exit ${r.status})`);
  }
  return r.stdout.trim();
}

const download = (url, file) => run('curl', ['-fsSL', '--retry', '5', '--retry-delay', '5', '--retry-all-errors', '-o', file, url]);

function sha256(file) {
  return new Promise((ok, fail) => {
    const h = createHash('sha256');
    createReadStream(file).on('data', (d) => h.update(d)).on('end', () => ok(h.digest('hex'))).on('error', fail);
  });
}

const version = readFfmpegVersion(root);
const tag = ffmpegTag(version);
const name = `jellyfin-ffmpeg-${version}-source`;
const work = join(outDir, name);
rmSync(work, { recursive: true, force: true });
mkdirSync(join(work, 'deps'), { recursive: true });
mkdirSync(join(work, 'patches'), { recursive: true });

const manifest = [['kind', 'name', 'url', 'ref', 'resolved', 'pinned', 'fetched_from']];
const mirrored = [];
const unpinned = [];

const tagFile = join(work, `jellyfin-ffmpeg-${tag}.tar.gz`);
const tagUrl = `${UPSTREAM_REPO}/archive/refs/tags/${tag}.tar.gz`;
console.log(`fetch: ${tagUrl}`);
download(tagUrl, tagFile);
manifest.push(['tag', 'jellyfin-ffmpeg', tagUrl, tag, `sha256:${await sha256(tagFile)}`, 'yes', tagUrl]);

const buildScriptPath = run('tar', ['-tzf', tagFile]).split('\n').find((p) => /^[^/]+\/docker-build\.sh$/.test(p));
if (!buildScriptPath) throw new Error(`docker-build.sh not found in ${tagFile}`);
const sources = parseBuildSources(run('tar', ['-xzOf', tagFile, buildScriptPath]));

if (listOnly) {
  for (const s of sources) {
    const from = s.kind === 'git' ? gitFetchUrl(s.url) : s.url;
    console.log([s.kind, s.name, s.ref ?? '-', s.url, ...(from !== s.url ? [`via ${from}`] : [])].join('\t'));
  }
  console.log(`${sources.length} sources in ${buildScriptPath}`);
  rmSync(work, { recursive: true, force: true });
  process.exit(0);
}

for (const s of sources) {
  console.log(`fetch: ${s.kind} ${s.name} ${s.ref ?? ''}`);
  if (s.kind === 'git') {
    const dir = join(work, 'deps', s.name);
    const from = gitFetchUrl(s.url);
    const clone = ['clone', '--depth=1', ...(s.ref ? ['-b', s.ref] : []),
      ...(s.recursive ? ['--recurse-submodules', '--shallow-submodules'] : []), from, dir];
    run('git', clone, { stdio: ['ignore', 'pipe', 'pipe'] });
    const commit = run('git', ['-C', dir, 'rev-parse', 'HEAD']);
    // Ein Tag ist fest, ein Branch (oder gar kein -b) wandert weiter.
    const isTag = !!s.ref && run('git', ['ls-remote', '--tags', from, `refs/tags/${s.ref}`]) !== '';
    // Ein Branch auf dem Spiegel kann einen anderen Stand haben als upstream: nur Tags spiegeln.
    if (from !== s.url) {
      if (!isTag) throw new Error(`${s.name}: mirror ${from} only allowed for tags, got ${s.ref ?? 'default branch'}`);
      mirrored.push(`${s.name} (${s.url} via ${from})`);
    }
    if (s.recursive) {
      writeFileSync(join(work, 'deps', `${s.name}.submodules.txt`), `${run('git', ['-C', dir, 'submodule', 'status', '--recursive'])}\n`);
    }
    if (s.syncDeps) {
      run('python3', ['utils/git-sync-deps'], { cwd: dir, stdio: ['ignore', 'pipe', 'pipe'] });
    }
    manifest.push(['git', s.name, s.url, s.ref ?? '(default branch)', commit, isTag ? 'yes' : 'no', from]);
    if (!isTag) unpinned.push(`${s.name} (${s.ref ?? 'default branch'} → ${commit})`);
  } else {
    const dest = s.kind === 'patch' ? join(work, 'patches', s.name) : join(work, 'deps', basename(s.file ?? s.name));
    download(s.url, dest);
    manifest.push([s.kind, s.kind === 'patch' ? `${s.name} (→ ${s.target})` : s.name, s.url, '-', `sha256:${await sha256(dest)}`, 'yes', s.url]);
  }
}

writeFileSync(join(work, 'MANIFEST.tsv'), `${manifest.map((r) => r.join('\t')).join('\n')}\n`);
writeFileSync(join(work, 'README.md'), `# Corresponding Source: jellyfin-ffmpeg ${version}

The Snugshelf container image bundles the Debian/Ubuntu package \`jellyfin-ffmpeg8=${version}\` from
repo.jellyfin.org (GPL-3.0-or-later). This archive holds its source:

- \`jellyfin-ffmpeg-${tag}.tar.gz\`: the upstream tag ${UPSTREAM_REPO}/tree/${tag} (FFmpeg with Jellyfin's
  patches, \`debian/\` packaging and \`docker-build.sh\`, which describes the build).
- \`deps/\`: every library, driver and header set \`docker-build.sh\` downloads and builds into the package
  (amd64 and arm64), Git metadata removed. \`*.submodules.txt\` lists submodule commits.
- \`patches/\`: patches \`docker-build.sh\` applies to those trees, named \`<tree>-<commit>.patch\`.
- \`MANIFEST.tsv\`: URL, ref and the resolved commit or sha256 of every entry, and where it was fetched from.${mirrored.length ? `
  Fetched from the project's official mirror (same tag): ${mirrored.join(', ')}.` : ''}

Entries with \`pinned=no\` are cloned from a branch upstream. They hold the state at the time this archive was
made${unpinned.length ? `, which may differ from the one built into the package: ${unpinned.join(', ')}` : ''}.

Libraries installed from the Ubuntu archive as build or runtime dependencies are not part of this archive; their
source is available from Ubuntu (\`apt-get source <package>\`).
`);

const archive = join(outDir, `${name}.tar.xz`);
// Ressourcen-Deckel: xz mit höchstens 80 % der Kerne.
const threads = Math.max(1, Math.floor(cpus().length * 0.8));
run('tar', ['--exclude-vcs', '-cJf', archive, '-C', outDir, name], { env: { ...process.env, XZ_OPT: `-6 -T${threads}` } });
rmSync(work, { recursive: true, force: true });
const digest = await sha256(archive);
writeFileSync(`${archive}.sha256`, `${digest}  ${basename(archive)}\n`);
writeFileSync(join(outDir, 'version.txt'), `${version}\n`);
console.log(`fetch-jellyfin-ffmpeg-source: ${sources.length + 1} sources, ${archive} (${digest})`);
if (unpinned.length) console.warn(`fetch-jellyfin-ffmpeg-source: not pinned upstream: ${unpinned.join(', ')}`);
