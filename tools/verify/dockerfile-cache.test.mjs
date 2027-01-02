// node --test tools/verify/ (verify.js, CI-Job license:check)
import assert from 'node:assert/strict';
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..', '..');

export function buildArgNames(ci) {
  return [...new Set([...ci.matchAll(/--build-arg\s+([A-Z_][A-Z0-9_]*)=/g)].map((m) => m[1]))];
}

// Buildkit gibt jedes ARG einer Stage an alle folgenden RUN als Umgebung weiter, sein Wert gehört zum Cache-Schlüssel.
// Ein Wert, der sich je Pipeline ändert, baut also jeden RUN dahinter neu, auch wenn der ihn gar nicht braucht.
export function runsInvalidatedByArgs(dockerfile, perBuildArgs) {
  const instructions = dockerfile.replace(/\\\r?\n/g, ' ').split(/\r?\n/).map((l) => l.trim()).filter((l) => l && !l.startsWith('#'));
  const problems = [];
  let declared = [];
  for (const line of instructions) {
    const [keyword] = line.split(/\s+/, 1);
    switch (keyword.toUpperCase()) {
      case 'FROM':
        declared = [];
        break;
      case 'ARG': {
        const name = line.slice(3).trim().split('=')[0];
        if (perBuildArgs.includes(name)) declared.push(name);
        break;
      }
      case 'RUN': {
        const unused = declared.filter((a) => !new RegExp(`\\$\\{?${a}\\b`).test(line));
        if (unused.length) problems.push(`${line.slice(0, 80)} … (unbenutzt: ${unused.join(', ')})`);
        break;
      }
    }
  }
  return problems;
}

test('build args of the CI are found', () => {
  const ci = readFileSync(join(root, '.gitlab-ci.yml'), 'utf8');
  assert.deepEqual(buildArgNames(ci).sort(), ['FIRST_PARTY_KEY_FINGERPRINT', 'SOURCE_REVISION', 'SOURCE_URL', 'VERSION']);
});

test('no RUN in the Dockerfile follows a per-build ARG it does not use', () => {
  const ci = readFileSync(join(root, '.gitlab-ci.yml'), 'utf8');
  const dockerfile = readFileSync(join(root, 'Dockerfile'), 'utf8');
  assert.deepEqual(runsInvalidatedByArgs(dockerfile, buildArgNames(ci)), []);
});

test('the check flags an unused ARG, accepts a used one and resets at FROM', () => {
  const args = ['VERSION'];
  assert.equal(runsInvalidatedByArgs('FROM a\nARG VERSION=1\nRUN apt-get install x', args).length, 1);
  assert.deepEqual(runsInvalidatedByArgs('FROM a\nARG VERSION=1\nRUN build \\\n  /p:Version=$VERSION', args), []);
  assert.deepEqual(runsInvalidatedByArgs('FROM a\nARG VERSION\nRUN echo ${VERSION}', args), []);
  assert.deepEqual(runsInvalidatedByArgs('FROM a\nARG VERSION\nFROM b\nRUN apt-get install x', args), []);
  assert.deepEqual(runsInvalidatedByArgs('FROM a\nRUN apt-get install x\nARG VERSION\nLABEL v=$VERSION', args), []);
  assert.deepEqual(runsInvalidatedByArgs('FROM a\nARG OTHER\nRUN x', args), []);
});

/** Instructions with continuation lines joined and comments dropped, each with the name of its stage. */
export function instructions(dockerfile) {
  let stage = '';
  return dockerfile.replace(/\\\r?\n/g, ' ').split(/\r?\n/).map((l) => l.trim()).filter((l) => l && !l.startsWith('#')).map((line) => {
    const from = /^FROM\s+.*\sAS\s+(\S+)\s*$/i.exec(line);
    if (/^FROM\s/i.test(line)) stage = from ? from[1] : '';
    return { stage, line };
  });
}

const SECRET_MOUNT = 'RUN --mount=type=secret,id=addon_signing_key ';

test('the signing key secret is mounted only by the publish RUN of the build stage, never copied or kept', () => {
  const all = instructions(readFileSync(join(root, 'Dockerfile'), 'utf8'));
  const mentions = all.filter((i) => /addon_signing_key|\/run\/secrets/.test(i.line));
  assert.equal(mentions.length, 1, mentions.map((i) => i.line.slice(0, 80)).join('\n'));
  const [run] = mentions;
  assert.equal(run.stage, 'build');
  assert.ok(run.line.startsWith(SECRET_MOUNT), run.line.slice(0, 80));
  assert.match(run.line, /dotnet publish src\/Snugshelf\.Server\/Snugshelf\.Server\.csproj /);
  assert.match(run.line, /if \[ -f "\$signing_key" \]; then signing_property="\/p:SnugshelfAddonSigningKeyFile=\$signing_key"/);
  assert.doesNotMatch(run.line, /\b(cp|mv|cat|install)\b[^;&]*\$signing_key/);
});

test('FIRST_PARTY_KEY_FINGERPRINT is declared only in the build stage and fails the publish RUN on another bundle key', () => {
  const all = instructions(readFileSync(join(root, 'Dockerfile'), 'utf8'));
  const declared = all.filter((i) => /^ARG\s+FIRST_PARTY_KEY_FINGERPRINT\b/.test(i.line));
  assert.deepEqual(declared.map((i) => i.stage), ['build']);
  const used = all.filter((i) => i.line.includes('FIRST_PARTY_KEY_FINGERPRINT') && !i.line.startsWith('ARG'));
  assert.equal(used.length, 1);
  const [run] = used;
  assert.ok(run.line.startsWith(SECRET_MOUNT), 'the check is not part of the publish RUN');
  const publish = run.line.indexOf('dotnet publish');
  const check = run.line.indexOf('addons fingerprint /app/addons/first-party/first-party-key.pub');
  assert.ok(publish >= 0 && check > publish, 'the fingerprint check does not follow the publish');
  assert.match(run.line, /if \[ -n "\$FIRST_PARTY_KEY_FINGERPRINT" \]; then/);
  assert.match(run.line, /if \[ "\$actual" != "\$FIRST_PARTY_KEY_FINGERPRINT" \]; then [^;]*; exit 1;/);
});

test('instructions() names the stage of every instruction', () => {
  const all = instructions('FROM a AS one\nRUN x \\\n  y\n# c\nFROM b\nARG Z');
  assert.deepEqual(all, [
    { stage: 'one', line: 'FROM a AS one' },
    { stage: 'one', line: 'RUN x    y' },
    { stage: '', line: 'FROM b' },
    { stage: '', line: 'ARG Z' },
  ]);
});

test('every first-party addon project of the server is restored in locked mode in the restore layer, and the publish locks the nested restore', () => {
  const server = readFileSync(join(root, 'src', 'Snugshelf.Server', 'Snugshelf.Server.csproj'), 'utf8');
  const addons = [...server.matchAll(/<FirstPartyAddon Include="\.\.\/([^"$]+)"/g)].map((m) => m[1]);
  assert.deepEqual(addons, ['Snugshelf.Addons.Arr/Snugshelf.Addons.Arr.csproj', 'Snugshelf.Addons.Nfo/Snugshelf.Addons.Nfo.csproj', 'Snugshelf.Addons.Plex/Snugshelf.Addons.Plex.csproj', 'Snugshelf.Addons.Tmdb/Snugshelf.Addons.Tmdb.csproj', 'Snugshelf.Addons.Video/Snugshelf.Addons.Video.csproj', 'Snugshelf.Addons.YouTube/Snugshelf.Addons.YouTube.csproj']);
  const all = instructions(readFileSync(join(root, 'Dockerfile'), 'utf8'));
  const restore = all.find((i) => i.stage === 'build' && i.line.startsWith('RUN dotnet restore'));
  for (const project of ['Snugshelf.Server/Snugshelf.Server.csproj', ...addons]) {
    assert.ok(restore.line.includes(`dotnet restore src/${project} --locked-mode`), `${project} is not restored in locked mode`);
  }
  assert.match(all.find((i) => i.line.includes('dotnet publish')).line, / \/p:RestoreLockedMode=true /);
});

const release = (version) => version.split('-', 1)[0].split('.').map(Number);
const atLeast = (version, minimum) => {
  const [a, b] = [release(version), release(minimum)];
  const i = a.findIndex((n, at) => n !== b[at]);
  return i === -1 ? !version.includes('-') : a[i] > b[i];
};

test('an image built without VERSION has a server version every bundled addon accepts', () => {
  assert.deepEqual([atLeast('0.0.0-local', '0.0.1'), atLeast('0.0.1-local', '0.0.1'), atLeast('0.0.1', '0.0.1'), atLeast('0.1.0-local', '0.0.1')], [false, false, true, true]);
  const defaults = [...readFileSync(join(root, 'Dockerfile'), 'utf8').matchAll(/^ARG VERSION=(\S+)$/gm)].map((m) => m[1]);
  assert.deepEqual(defaults, ['0.1.0-local', '0.1.0-local']);
  const manifests = readdirSync(join(root, 'src')).map((d) => join(root, 'src', d, 'addon.json')).filter((f) => existsSync(f)).map((f) => JSON.parse(readFileSync(f, 'utf8')));
  assert.deepEqual(manifests.map((m) => m.id).sort(), ['snugshelf.arr', 'snugshelf.nfo', 'snugshelf.plex', 'snugshelf.tmdb', 'snugshelf.video', 'snugshelf.youtube']);
  assert.deepEqual(manifests.filter((m) => !atLeast(defaults[0], m.minServerVersion)).map((m) => m.id), []);
});
