// Lizenz-Prüfung (D14, M0 T5): alle ausgelieferten NuGet-Pakete (Server samt transitiver Abhängigkeiten) und alle
// npm-Pakete der WebUI (nur production) gegen tools/licenses/allowed.json. Abweichungen nur per Eintrag in
// tools/licenses/exceptions.json ({"<paket>": "<Begründung>"}). Schreibt THIRD-PARTY-NOTICES.md (oder argv[2]) und daneben
// third-party-programs.json (mitgelieferte Programme, liest GET /api/v1/system/licenses für die „Über“-Seite).
// Exit 0 = alles erlaubt, 1 = mindestens ein Paket verletzt die Allowlist.
import { spawnSync } from 'node:child_process';
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, resolve } from 'node:path';
import { ffmpegSourceUrl, readFfmpegVersion } from './licenses/jellyfin-ffmpeg.mjs';

const root = resolve(import.meta.dirname, '..');
const out = resolve(process.argv[2] ?? join(root, 'THIRD-PARTY-NOTICES.md'));
const allowed = new Set(JSON.parse(readFileSync(join(root, 'tools/licenses/allowed.json'), 'utf8')));
const exceptions = JSON.parse(readFileSync(join(root, 'tools/licenses/exceptions.json'), 'utf8'));
const win = process.platform === 'win32';

function run(cmd, args, cwd = root) {
  const r = spawnSync(win && cmd === 'npx' ? 'npx.cmd' : cmd, args, { cwd, encoding: 'utf8', shell: win, maxBuffer: 64 * 1024 * 1024 });
  if (r.error) throw r.error;
  return r;
}

/** SPDX-Ausdruck: OR = eine Wahl genügt, AND = alle nötig. Unbekannte Angaben ("MIT*", "SEE LICENSE IN …") sind nicht erlaubt. */
export function isAllowed(expression) {
  const e = String(expression ?? '').trim().replace(/^\((.*)\)$/, '$1');
  if (e === '') return false;
  if (/\sOR\s/i.test(e)) return e.split(/\s+OR\s+/i).some(isAllowed);
  if (/\sAND\s/i.test(e)) return e.split(/\s+AND\s+/i).every(isAllowed);
  return allowed.has(e.replace(/^\(|\)$/g, ''));
}

const tmp = mkdtempSync(join(tmpdir(), 'snugshelf-licenses-'));
try {
  // --- NuGet --------------------------------------------------------------
  if (run('dotnet', ['tool', 'restore']).status !== 0) throw new Error('dotnet tool restore failed');
  // nuget-license liest project.assets.json, in einem frischen CI-Checkout fehlt die noch.
  if (run('dotnet', ['restore', 'src/Snugshelf.Server/Snugshelf.Server.csproj', '--locked-mode']).status !== 0) {
    throw new Error('dotnet restore failed');
  }
  const nugetFile = join(tmp, 'nuget.json');
  const nugetRun = run('dotnet', [
    'nuget-license', '-i', 'src/Snugshelf.Server/Snugshelf.Server.csproj', '-t',
    // Packages whose nuspec carries no license (each also justified in exceptions.json).
    '-override', 'tools/licenses/nuget-overrides.json',
    '-o', 'Json', '-fo', nugetFile,
  ]);
  if (nugetRun.status !== 0) {
    process.stderr.write(nugetRun.stdout + nugetRun.stderr);
    throw new Error(`nuget-license failed (exit ${nugetRun.status})`);
  }
  const nuget = JSON.parse(readFileSync(nugetFile, 'utf8')).map((p) => ({
    name: p.PackageId,
    version: p.PackageVersion,
    license: p.License ?? '',
    url: p.PackageProjectUrl || p.LicenseUrl || '',
    copyright: p.Copyright ?? '',
  }));

  // --- npm (nur was im Bundle landet) --------------------------------------
  const npmRun = run('npx', ['license-checker-rseidelsohn', '--production', '--excludePrivatePackages', '--json'], join(root, 'web'));
  if (npmRun.status !== 0) {
    process.stderr.write(npmRun.stderr);
    throw new Error('license-checker failed (is web/node_modules installed? npm ci)');
  }
  const npm = Object.entries(JSON.parse(npmRun.stdout)).map(([id, p]) => {
    const at = id.lastIndexOf('@');
    return {
      name: id.slice(0, at),
      version: id.slice(at + 1),
      license: Array.isArray(p.licenses) ? p.licenses.join(' AND ') : (p.licenses ?? ''),
      url: p.repository ?? '',
      copyright: p.copyright ?? p.publisher ?? '',
    };
  });

  // --- Prüfen --------------------------------------------------------------
  const violations = [...nuget.map((p) => ['NuGet', p]), ...npm.map((p) => ['npm', p])]
    .filter(([, p]) => !isAllowed(p.license) && !(p.name in exceptions))
    .map(([kind, p]) => `${kind} ${p.name}@${p.version}: '${p.license || 'unknown'}'`);

  // --- Mitgelieferte Programme im Image (DEPLOYMENT) ----------------------
  // Link: Tag upstream oder SNUGSHELF_FFMPEG_SOURCE_URL (Quellarchiv, tools/fetch-jellyfin-ffmpeg-source.mjs).
  const ffmpegVersion = readFfmpegVersion(root);
  // Gleiche Zeilen wie die Tabelle „Bundled programs“, als JSON für den Server (Api/ThirdPartyLicenses.cs).
  const programs = [
    { name: 'jellyfin-ffmpeg (jellyfin-ffmpeg8)', version: ffmpegVersion, license: 'GPL-3.0-or-later', sourceUrl: ffmpegSourceUrl(ffmpegVersion) },
    { name: 'PostgreSQL client (postgresql-client-18, -19)', version: '18, 19 (apt.postgresql.org)', license: 'PostgreSQL', sourceUrl: 'https://www.postgresql.org/ftp/source/' },
    { name: '.NET / ASP.NET Core runtime', version: '10.0', license: 'MIT', sourceUrl: 'https://github.com/dotnet/dotnet' },
  ];

  const table = (rows) =>
    ['| Package | Version | License | Project |', '|---|---|---|---|',
      ...rows.sort((a, b) => a.name.localeCompare(b.name)).map((p) => `| ${p.name} | ${p.version} | ${p.license} | ${p.url} |`)].join('\n');

  const notices = `# Third-party notices

Snugshelf is licensed under AGPL-3.0-only. The container image bundles the following third-party software.
This file is generated by \`tools/check-licenses.sh\`, do not edit it by hand.

## Bundled programs

| Program | Version | License | Source |
|---|---|---|---|
${programs.map((p) => `| ${p.name} | ${p.version} | ${p.license} | ${p.sourceUrl} |`).join('\n')}

## .NET packages

${table(nuget)}

## WebUI packages (npm)

${table(npm)}
`;
  writeFileSync(out, notices);
  writeFileSync(join(dirname(out), 'third-party-programs.json'), `${JSON.stringify(programs, null, 2)}\n`);
  console.log(`check-licenses: ${nuget.length} NuGet and ${npm.length} npm packages, notices in ${out}`);

  if (violations.length > 0) {
    console.error('check-licenses: not on the allowlist (tools/licenses/allowed.json), add a justified exception or replace:');
    for (const v of violations) console.error(`  ${v}`);
    process.exitCode = 1;
  }
} finally {
  rmSync(tmp, { recursive: true, force: true });
}
