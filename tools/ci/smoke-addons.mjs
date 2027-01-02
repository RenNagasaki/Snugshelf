// CI job smoke:image pipes this into a node container that shares the network of the started image:
//   node --input-type=module - <base url> <admin user> < tools/ci/smoke-addons.mjs   (password in SMOKE_ADMIN_PASSWORD)
// Exit 0 when every bundled first-party addon is loaded and the library types are the expected ones, 1 with one line per problem.
import { fileURLToPath } from 'node:url';

const ARR_ADDON = 'snugshelf.arr';
const NFO_ADDON = 'snugshelf.nfo';
const PLEX_ADDON = 'snugshelf.plex';
const TMDB_ADDON = 'snugshelf.tmdb';
const VIDEO_ADDON = 'snugshelf.video';
const YOUTUBE_ADDON = 'snugshelf.youtube';
export const FIRST_PARTY_ADDONS = [ARR_ADDON, NFO_ADDON, PLEX_ADDON, TMDB_ADDON, VIDEO_ADDON, YOUTUBE_ADDON];
export const LIBRARY_TYPES = [['movies', VIDEO_ADDON], ['shows', VIDEO_ADDON], ['clips', VIDEO_ADDON], ['youtube', YOUTUBE_ADDON]];

const REQUEST_TIMEOUT_MS = 60_000;

/** The package version of a server build: a `dev` or `local` version carries a content suffix (ADDONS.md 7.5). */
export function isPackageVersion(packageVersion, serverVersion) {
  if (!/(dev|local)$/.test(serverVersion)) return packageVersion === serverVersion;
  return packageVersion.startsWith(`${serverVersion}.c`) && /^[0-9a-f]{8}$/.test(packageVersion.slice(serverVersion.length + 2));
}

export function smokeProblems({ serverVersion, addons, types }) {
  const problems = [];
  for (const id of FIRST_PARTY_ADDONS) {
    const addon = addons.find((a) => a.id === id);
    if (!addon) {
      problems.push(`${id} is not in GET /addons (${addons.map((a) => a.id).join(', ') || 'empty list'})`);
      continue;
    }
    if (addon.status !== 'loaded') problems.push(`${id} is ${addon.status}, not loaded: ${addon.reason ?? 'no reason'}`);
    if (addon.firstParty !== true) problems.push(`${id} is not marked as first-party`);
    if (!isPackageVersion(addon.version, serverVersion)) problems.push(`${id} has version ${addon.version}, the server ${serverVersion}`);
  }
  const text = (list) => list.map(([name, addonId]) => `${name}=${addonId}`).join(', ');
  const actual = text(types.map((t) => [t.name, t.addonId]));
  if (actual !== text(LIBRARY_TYPES)) problems.push(`GET /library-types lists ${actual || 'nothing'}, expected ${text(LIBRARY_TYPES)}`);
  return problems;
}

async function call(baseUrl, path, { token, body } = {}) {
  const response = await fetch(new URL(`api/v1/${path}`, baseUrl), {
    method: body ? 'POST' : 'GET',
    headers: { ...(body && { 'content-type': 'application/json' }), ...(token && { authorization: `Bearer ${token}` }) },
    body: body && JSON.stringify(body),
    signal: AbortSignal.timeout(REQUEST_TIMEOUT_MS),
  });
  if (!response.ok) throw new Error(`${path} answered ${response.status}: ${await response.text()}`);
  return response.json();
}

async function main([baseUrl, username]) {
  const password = process.env.SMOKE_ADMIN_PASSWORD;
  if (!baseUrl || !username || !password) {
    console.error('usage: SMOKE_ADMIN_PASSWORD=<password> smoke-addons.mjs <base url> <admin user>');
    return 2;
  }
  const { accessToken: token } = await call(baseUrl, 'auth/login', {
    body: { username, password, deviceId: null, deviceName: 'smoke', platform: 'ci', appVersion: null },
  });
  const { version: serverVersion } = await call(baseUrl, 'system/info');
  const { addons } = await call(baseUrl, 'addons', { token });
  const { types } = await call(baseUrl, 'library-types', { token });
  console.log(`server ${serverVersion}, addons: ${addons.map((a) => `${a.id} ${a.version} ${a.status}`).join(', ') || 'none'}`);
  console.log(`library types: ${types.map((t) => `${t.name} (${t.addonId ?? 'built in'})`).join(', ') || 'none'}`);
  const problems = smokeProblems({ serverVersion, addons, types });
  for (const problem of problems) console.error(`ERROR: ${problem}`);
  return problems.length ? 1 : 0;
}

// Read from stdin the module has no file, and `node -` leaves "-" in argv[1].
if (process.argv[1] === '-' || process.argv[1] === fileURLToPath(import.meta.url)) {
  process.exitCode = await main(process.argv.slice(2));
}
