// node --test tools/verify/ (verify.js full, CI job license:check). Builds the server in its own temp artifacts folder
// with the first-party fixture in the bundle (D175, work package scope item 12); skipped under VERIFY_LEVEL=quick.
import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { createHash, createPublicKey, verify } from 'node:crypto';
import { cpSync, existsSync, mkdtempSync, readdirSync, readFileSync, realpathSync, rmSync, writeFileSync, mkdirSync } from 'node:fs';
import { availableParallelism, tmpdir } from 'node:os';
import { basename, dirname, join } from 'node:path';
import { after, before, describe, test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { inflateRawSync } from 'node:zlib';

const root = join(dirname(fileURLToPath(import.meta.url)), '..', '..');
const serverProject = join(root, 'src', 'Snugshelf.Server', 'Snugshelf.Server.csproj');
const fixtureDir = join(root, 'tests', 'Snugshelf.Addons.Fixtures.FirstParty');
const fixtureProject = join(fixtureDir, 'Snugshelf.Addons.Fixtures.FirstParty.csproj');
const openApi = join(root, 'docs', 'api', 'openapi.json');
const BUNDLE = ['addons', 'first-party'];
const KEY_FILE = 'first-party-key.pub';
const PACKAGE = 'snugshelf.fixture.snugaddon';
const SERVER_PACKAGES = ['snugshelf.arr.snugaddon', 'snugshelf.nfo.snugaddon', 'snugshelf.plex.snugaddon', 'snugshelf.tmdb.snugaddon', 'snugshelf.video.snugaddon', 'snugshelf.youtube.snugaddon'];

function skipReason() {
  if ((process.env.VERIFY_LEVEL || 'full').toLowerCase() === 'quick') return 'VERIFY_LEVEL=quick (runs in the full check and in CI)';
  if (spawnSync('dotnet', ['--version'], { stdio: 'ignore' }).status !== 0) return 'dotnet not found';
  return false;
}
const skip = skipReason();
if (skip) console.log(`first-party-pack.test.mjs skipped: ${skip}`);

const cpus = Number(process.env.SNUGSHELF_BUILD_CPUS) || Math.max(1, Math.floor(availableParallelism() * 0.8));

function dotnet(args, { expectFailure = false, env = {} } = {}) {
  const r = spawnSync('dotnet', args, { cwd: root, encoding: 'utf8', env: { ...process.env, ...env }, maxBuffer: 256 * 1024 * 1024 });
  const output = `${r.stdout ?? ''}${r.stderr ?? ''}`;
  const failed = r.status !== 0;
  if (failed !== expectFailure) {
    assert.fail(`dotnet ${args.join(' ')} exited ${r.status}:\n${output.split('\n').slice(-60).join('\n')}`);
  }
  return output;
}

function msbuild(verb, artifacts, properties, project = serverProject) {
  return [verb, project, '-c', 'Debug', '--artifacts-path', artifacts, '-nologo', '-v', 'q', `-m:${cpus}`, '-nodeReuse:false',
    ...Object.entries(properties).map(([k, v]) => `-p:${k}=${v}`)];
}

/** Every file of a zip by name (stored or deflated entries, read through the central directory). */
export function readZip(buffer) {
  let end = buffer.length - 22;
  while (end >= 0 && buffer.readUInt32LE(end) !== 0x06054b50) end--;
  assert.ok(end >= 0, 'no end of central directory');
  const count = buffer.readUInt16LE(end + 10);
  let at = buffer.readUInt32LE(end + 16);
  const files = new Map();
  for (let i = 0; i < count; i++) {
    assert.equal(buffer.readUInt32LE(at), 0x02014b50, 'bad central directory entry');
    const method = buffer.readUInt16LE(at + 10);
    const size = buffer.readUInt32LE(at + 20);
    const nameLength = buffer.readUInt16LE(at + 28);
    const extraLength = buffer.readUInt16LE(at + 30);
    const commentLength = buffer.readUInt16LE(at + 32);
    const local = buffer.readUInt32LE(at + 42);
    const name = buffer.toString('utf8', at + 46, at + 46 + nameLength);
    const dataAt = local + 30 + buffer.readUInt16LE(local + 26) + buffer.readUInt16LE(local + 28);
    const data = buffer.subarray(dataAt, dataAt + size);
    files.set(name, method === 8 ? inflateRawSync(data) : Buffer.from(data));
    at += 46 + nameLength + extraLength + commentLength;
  }
  return files;
}

const sha256 = (bytes) => createHash('sha256').update(bytes).digest('hex');
const publicDer = (path) => Buffer.from(readFileSync(path, 'utf8').trim(), 'base64');
const fingerprint = (path) => sha256(publicDer(path));

/** The signed text of ADDONS.md 7.3 written out from the spec, independent of the server's implementation. */
export function signedText(files) {
  const names = [...files.keys()].filter((n) => n !== 'signature.json' && !n.endsWith('/')).sort();
  return ['snugshelf-addon-v1', `manifest ${sha256(files.get('addon.json'))}`, ...names.map((n) => `${sha256(files.get(n))} ${n}`)]
    .map((line) => `${line}\n`).join('');
}

/** `<version>.c<8 hex>` over the packed files with the fixture's own addon.json, so before the version was stamped. */
function suffixedVersion(version, packagePath) {
  const files = readZip(readFileSync(packagePath));
  files.set('addon.json', readFileSync(join(fixtureDir, 'addon.json')));
  return `${version}.c${sha256(Buffer.from(signedText(files), 'utf8')).slice(0, 8)}`;
}

/** Asserts the package is signed by the public key file and returns its manifest. */
function assertSignedBy(packagePath, publicKeyPath) {
  const files = readZip(readFileSync(packagePath));
  const signature = JSON.parse(files.get('signature.json').toString('utf8'));
  assert.equal(signature.key, fingerprint(publicKeyPath));
  const key = createPublicKey({ key: publicDer(publicKeyPath), format: 'der', type: 'spki' });
  assert.equal(verify(null, Buffer.from(signedText(files), 'utf8'), key, Buffer.from(signature.signature, 'base64')), true, 'signature does not verify');
  return JSON.parse(files.get('addon.json').toString('utf8'));
}

function filesBelow(dir) {
  if (!existsSync(dir)) return [];
  return readdirSync(dir, { recursive: true, withFileTypes: true })
    .filter((e) => e.isFile())
    .map((e) => join(e.parentPath, e.name));
}

/** The one folder below `base` that holds `file` (artifacts layout: <base>/<project>/<pivot>/). */
function folderWith(base, file) {
  const hits = filesBelow(base).filter((p) => p.endsWith(`/${file}`) || p.endsWith(`\\${file}`)).map(dirname);
  assert.equal(hits.length, 1, `expected one ${file} below ${base}, found ${hits.length}`);
  return hits[0];
}

/** A project outside the repository with the fixture's sources and one more packed file, `content.txt`. */
function writeFixtureCopy(folder, properties = '') {
  mkdirSync(folder);
  const project = join(folder, 'FirstPartyCopy.csproj');
  writeFileSync(join(folder, 'content.txt'), 'one\n');
  writeFileSync(project, `<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <AssemblyName>Snugshelf.Addons.Fixtures.FirstParty</AssemblyName>
    <EnableDynamicLoading>true</EnableDynamicLoading>
    ${properties}
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="${join(fixtureDir, '*.cs')}" />
    <None Include="${join(fixtureDir, 'addon.json')}" Link="addon.json" CopyToOutputDirectory="PreserveNewest" />
    <None Include="content.txt" CopyToOutputDirectory="PreserveNewest" />
    <ProjectReference Include="${join(root, 'src', 'Snugshelf.Addons.Abstractions', 'Snugshelf.Addons.Abstractions.csproj')}" Private="false" ExcludeAssets="runtime" />
  </ItemGroup>
</Project>
`);
  return project;
}

describe('first-party bundle build (D175)', { skip }, () => {
  let work;
  let artifacts;
  let serverBin;
  let serverPublish;
  let serverObj;
  let ephemeralKey;
  let ephemeralAfterFirstBuild;
  let firstVersion;
  let openApiBefore;
  let openApiAfter;
  const started = Date.now();

  const bundleOf = (folder) => join(folder, ...BUNDLE);
  const bundledVersion = (bin = serverBin) => assertSignedBy(join(bundleOf(bin), PACKAGE), join(bundleOf(bin), KEY_FILE)).version;
  const cli = (...args) => dotnet([join(serverBin, 'Snugshelf.Server.dll'), 'addons', ...args]).trim();

  before(() => {
    // Real path: NuGet writes project references relative to it, and macOS temp folders sit behind a symlink.
    work = realpathSync(mkdtempSync(join(tmpdir(), 'snugshelf-first-party-')));
    artifacts = join(work, 'artifacts');
    openApiBefore = readFileSync(openApi);
    dotnet(msbuild('build', artifacts, { FirstPartyAddonExtra: fixtureProject, SourceRevisionId: 'a'.repeat(40) }));
    openApiAfter = readFileSync(openApi);
    serverBin = folderWith(join(artifacts, 'bin'), 'Snugshelf.Server.dll');
    serverObj = join(artifacts, 'obj', 'Snugshelf.Server');
    ephemeralKey = join(serverObj, 'first-party-key', 'signing-key');
    ephemeralAfterFirstBuild = readFileSync(ephemeralKey);
    firstVersion = bundledVersion();
    dotnet(msbuild('publish', artifacts, { FirstPartyAddonExtra: fixtureProject }));
    serverPublish = folderWith(join(artifacts, 'publish'), 'Snugshelf.Server.dll');
  });

  after(() => {
    if (work) rmSync(work, { recursive: true, force: true });
    console.log(`first-party-pack.test.mjs: ${Math.round((Date.now() - started) / 1000)} s`);
  });

  test('a build with FirstPartyAddonExtra writes the signed fixture package and the bundle key into addons/first-party/', () => {
    const bundle = bundleOf(serverBin);
    assert.deepEqual(readdirSync(bundle).sort(), [KEY_FILE, ...[PACKAGE, ...SERVER_PACKAGES].sort()]);
    assert.equal(fingerprint(join(bundle, KEY_FILE)), fingerprint(`${ephemeralKey}.pub`));
    assert.equal(cli('fingerprint', join(bundle, KEY_FILE)), fingerprint(join(bundle, KEY_FILE)));
    const manifest = assertSignedBy(join(bundle, PACKAGE), join(bundle, KEY_FILE));
    assert.equal(manifest.id, 'snugshelf.fixture');
    assert.match(manifest.version, /^0\.1\.0-dev\.c[0-9a-f]{8}$/);
    assert.equal(manifest.version, suffixedVersion('0.1.0-dev', join(bundle, PACKAGE)));
    assert.equal(manifest.version, firstVersion, 'the build of publish gave equal content another version');
    const assembly = readZip(readFileSync(join(bundle, PACKAGE))).get('Snugshelf.Addons.Fixtures.FirstParty.dll');
    assert.ok(assembly.includes('/_/artifacts/'), 'no mapped symbol path in the assembly');
    assert.deepEqual([root, work].filter((folder) => assembly.includes(folder)), [], 'the assembly names a local folder');
  });

  test('the publish output carries the same bundle files as the build output', () => {
    const published = bundleOf(serverPublish);
    assert.deepEqual(readdirSync(published).sort(), [KEY_FILE, ...[PACKAGE, ...SERVER_PACKAGES].sort()]);
    for (const name of [KEY_FILE, PACKAGE, ...SERVER_PACKAGES]) {
      assert.equal(sha256(readFileSync(join(published, name))), sha256(readFileSync(join(bundleOf(serverBin), name))), name);
    }
  });

  test('the second keyless build in the same obj (the one of publish) keeps the ephemeral key', () => {
    assert.equal(sha256(readFileSync(ephemeralKey)), sha256(ephemeralAfterFirstBuild));
  });

  test('a Debug build leaves docs/api/openapi.json byte-identical', () => {
    assert.ok(openApiBefore.equals(openApiAfter), 'the build rewrote docs/api/openapi.json (stale in the checkout, or the bundle changed the export)');
  });

  test('with SnugshelfAddonSigningKeyFile the bundle key is its public half and no file under obj or the outputs holds the private key', () => {
    const keys = join(work, 'given-key');
    mkdirSync(keys);
    const given = join(keys, 'production');
    cli('keygen', '--private', given, '--public', `${given}.pub`);
    dotnet(msbuild('publish', artifacts, { FirstPartyAddonExtra: fixtureProject, SnugshelfAddonSigningKeyFile: given }));
    for (const folder of [serverBin, serverPublish]) {
      const bundle = bundleOf(folder);
      assert.equal(readFileSync(join(bundle, KEY_FILE), 'utf8'), readFileSync(`${given}.pub`, 'utf8'));
      assertSignedBy(join(bundle, PACKAGE), `${given}.pub`);
    }
    assert.equal(sha256(readFileSync(ephemeralKey)), sha256(ephemeralAfterFirstBuild), 'the given key replaced the ephemeral one');

    const text = readFileSync(given, 'utf8').trim();
    const der = Buffer.from(text, 'base64');
    const needles = [Buffer.from(text, 'utf8'), der, der.subarray(der.length - 32)];
    const holders = filesBelow(artifacts).filter((path) => {
      const bytes = readFileSync(path);
      return needles.some((needle) => bytes.includes(needle));
    });
    assert.deepEqual(holders, []);
  });

  test('a project referencing the server gets none of the bundle files', () => {
    const consumer = join(work, 'Consumer');
    mkdirSync(consumer);
    writeFileSync(join(consumer, 'Consumer.csproj'), `<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <OutputType>Exe</OutputType>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="${serverProject}" />
  </ItemGroup>
</Project>
`);
    writeFileSync(join(consumer, 'Program.cs'), 'System.Console.WriteLine();\n');
    dotnet(['build', join(consumer, 'Consumer.csproj'), '-c', 'Debug', '--artifacts-path', artifacts, '-nologo', '-v', 'q', `-m:${cpus}`,
      '-nodeReuse:false', `-p:FirstPartyAddonExtra=${fixtureProject}`]);
    const consumerBin = folderWith(join(artifacts, 'bin', 'Consumer'), 'Consumer.dll');
    assert.ok(existsSync(join(consumerBin, 'Snugshelf.Server.dll')), 'the server was not copied, so the check proves nothing');
    assert.deepEqual(filesBelow(consumerBin).filter((p) => p.endsWith('.snugaddon') || p.endsWith(KEY_FILE)), []);
  });

  test('a given server version is the package version as it is, without the commit', () => {
    dotnet(msbuild('build', artifacts, { FirstPartyAddonExtra: fixtureProject, Version: '1.2.3-edge.7', SourceRevisionId: 'a'.repeat(40) }));
    assert.equal(bundledVersion(), '1.2.3-edge.7');
  });

  test('the same source in another folder and at another commit gives the same dev version', () => {
    const checkout = join(work, 'another', 'checkout');
    const sources = ['src', 'tests/Directory.Build.props', 'tests/Directory.Build.targets', 'tests/Snugshelf.Addons.Fixtures.Shared',
      'tests/Snugshelf.Addons.Fixtures.FirstParty', 'Directory.Build.props', 'Directory.Packages.props', 'global.json', 'nuget.config'];
    for (const path of sources) {
      cpSync(join(root, path), join(checkout, path), { recursive: true, filter: (from) => !['bin', 'obj', 'wwwroot'].includes(basename(from)) });
    }
    mkdirSync(join(checkout, 'docs', 'api'), { recursive: true });
    const otherArtifacts = join(work, 'another', 'artifacts');
    dotnet(msbuild('build', otherArtifacts, {
      FirstPartyAddonExtra: join(checkout, 'tests', basename(fixtureDir), basename(fixtureProject)),
      SourceRevisionId: 'b'.repeat(40),
    }, join(checkout, 'src', 'Snugshelf.Server', 'Snugshelf.Server.csproj')));
    assert.equal(bundledVersion(folderWith(join(otherArtifacts, 'bin'), 'Snugshelf.Server.dll')), firstVersion);
  });

  test('other content under the same dev version is another version; CI=true restores in locked mode, so a stale lock file fails', () => {
    const folder = join(work, 'content');
    const project = writeFixtureCopy(folder, '<RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>');
    const lockFile = join(folder, 'packages.lock.json');
    const versionWith = (content, CI) => {
      writeFileSync(join(folder, 'content.txt'), content);
      dotnet(msbuild('build', artifacts, { FirstPartyAddonExtra: project }), { env: { CI } });
      assert.equal(bundledVersion(), suffixedVersion('0.1.0-dev', join(bundleOf(serverBin), PACKAGE)));
      return bundledVersion();
    };
    const one = versionWith('one\n', '');
    assert.notEqual(versionWith('two\n', 'true'), one);

    const stale = '{ "version": 1, "dependencies": { "net10.0": {} } }';
    writeFileSync(lockFile, stale);
    // A restore that finds its own result in obj ends before it reads the lock file.
    rmSync(join(serverObj, 'first-party', 'FirstPartyCopy'), { recursive: true, force: true });
    const output = dotnet(msbuild('build', artifacts, { FirstPartyAddonExtra: project }), { expectFailure: true, env: { CI: 'true' } });
    assert.match(output, /FirstPartyCopy\.csproj.*NU1004/);
    assert.equal(readFileSync(lockFile, 'utf8'), stale);
  });

  test('two first-party projects with one addon id fail the build', () => {
    const project = writeFixtureCopy(join(work, 'duplicate'));
    const output = dotnet(msbuild('build', artifacts, { FirstPartyAddonExtra: `"${fixtureProject};${project}"` }), { expectFailure: true });
    assert.match(output, /The first-party addon projects .*FirstParty\.csproj and .*FirstPartyCopy\.csproj have the same addon id snugshelf\.fixture\./);
  });

  test('a build after obj is deleted creates a new ephemeral key', () => {
    const before = fingerprint(`${ephemeralKey}.pub`);
    rmSync(serverObj, { recursive: true, force: true });
    dotnet(msbuild('build', artifacts, { FirstPartyAddonExtra: fixtureProject }));
    const bundle = bundleOf(serverBin);
    const now = fingerprint(join(bundle, KEY_FILE));
    assert.notEqual(now, before);
    assert.equal(now, fingerprint(`${ephemeralKey}.pub`));
    assertSignedBy(join(bundle, PACKAGE), join(bundle, KEY_FILE));
  });
});
