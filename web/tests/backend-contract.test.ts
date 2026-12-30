// @vitest-environment node
// The WebUI side of the backend contract: tests/Snugshelf.ArchitectureTests/WebContract/web-contract.json is written by
// WebContractTests (.NET). Read at run time, never imported: tsc -b checks web/tests and the Docker web build sees only web/.
import { readFileSync, readdirSync } from 'node:fs';
import { describe, expect, it } from 'vitest';

type Json = null | boolean | number | string | Json[] | { [key: string]: Json };

interface Contract {
  cleanup: { errors: string[]; metadataErrors: string[]; librariesErrors: string[] };
  liveTv: { errors: string[]; notices: string[] };
  playback: { errors: string[]; notices: string[]; reasons: string[] };
  requests: { errors: string[]; notices: string[] };
  users: { errors: string[] };
  addons: { errors: string[]; notices: string[] };
  cleanupVocabulary: { fields: { field: string; valueKind: string }[] };
}

const repo = new URL('../../', import.meta.url);
const readJson = (relative: string): Json => JSON.parse(readFileSync(new URL(relative, repo), 'utf8')) as Json;
const contract = readJson('tests/Snugshelf.ArchitectureTests/WebContract/web-contract.json') as unknown as Contract;
const languages = ['de', 'en'];
const locale = (language: string, file: string): Json => readJson(`web/src/i18n/locales/${language}/${file}`);

const isObject = (node: Json | undefined): node is { [key: string]: Json } =>
  typeof node === 'object' && node !== null && !Array.isArray(node);

function child(node: Json | undefined, key: string): Json | undefined {
  return isObject(node) && Object.hasOwn(node, key) ? node[key] : undefined;
}

/** The value at a dotted code path, e.g. `cleanup.rule.not_found` below `errors`. */
function at(node: Json | undefined, code: string): Json | undefined {
  return code.split('.').reduce<Json | undefined>((n, part) => child(n, part), node);
}

function leafCount(node: Json | undefined): number {
  if (!isObject(node)) return 1;
  let sum = 0;
  for (const value of Object.values(node)) sum += leafCount(value);
  return sum;
}

const isText = (value: Json | undefined): boolean => typeof value === 'string' && value.length > 0;

/** Problems when `errors` lacks a non-empty text for one of `codes` (extra texts allowed). */
export function hasCodes(errors: Json | undefined, codes: string[]): string[] {
  return codes.filter((code) => !isText(at(errors, code))).map((code) => `missing or empty: ${code}`);
}

/** Problems when `errors` does not hold exactly `codes` as non-empty texts (dotted paths, leaves counted). */
export function exactCodes(errors: Json | undefined, codes: string[]): string[] {
  const problems = hasCodes(errors, codes);
  const leaves = leafCount(errors);
  if (leaves !== codes.length) problems.push(`holds ${String(leaves)} texts, expected ${String(codes.length)}`);
  return problems;
}

/** Problems when the flat object `node` does not have exactly `keys` (keys are not split at dots). */
export function exactKeys(node: Json | undefined, keys: string[]): string[] {
  if (!isObject(node)) return ['not an object'];
  const present = Object.keys(node);
  const duplicates = keys.filter((key, i) => keys.indexOf(key) !== i).map((key) => `duplicate code: ${key}`);
  return [
    ...duplicates,
    ...keys.filter((key) => !present.includes(key)).map((key) => `missing: ${key}`),
    ...present.filter((key) => !keys.includes(key)).map((key) => `extra: ${key}`),
  ];
}

/**
 * Files of the cleanup area that copy the vocabulary: three or more field names in single quotes, field names that are
 * also a value kind (`watchedBy`, `resolution`) do not count. Single fields with their own rule are allowed.
 */
export function vocabularyCopies(files: { name: string; text: string }[], vocabulary: Contract['cleanupVocabulary']): string[] {
  const kinds = new Set(vocabulary.fields.map((f) => f.valueKind));
  const fields = vocabulary.fields.map((f) => f.field).filter((f) => !kinds.has(f));
  return files
    .map((file) => ({ name: file.name, named: fields.filter((field) => file.text.includes(`'${field}'`)) }))
    .filter((file) => file.named.length >= 3)
    .map((file) => `${file.name}: ${file.named.join(', ')}`);
}

const cleanupSources = (): { name: string; text: string }[] => {
  const dir = new URL('web/src/cleanup/', repo);
  return readdirSync(dir, { withFileTypes: true })
    .filter((e) => e.isFile() && /\.tsx?$/.test(e.name) && !e.name.includes('.test.') && !e.name.startsWith('test'))
    .map((e) => ({ name: e.name, text: readFileSync(new URL(e.name, dir), 'utf8') }));
};

/** Request codes of the addon `snugshelf.arr` (`ArrSendFailures`, `ArrErrors.OverridesInvalid`); the fixture holds host codes only. */
const arrRequestCodes = ['unreachable', 'refused', 'season_unknown', 'instance_gone', 'overrides_invalid'].map((code) => `snugshelf.arr.${code}`);

const stripPlayback = (code: string): string => code.slice('playback.'.length);

describe.each(languages)('locale %s against the backend contract', (language) => {
  it('cleanup.json holds exactly the cleanup codes', () => {
    expect(exactCodes(child(locale(language, 'cleanup.json'), 'errors'), contract.cleanup.errors)).toEqual([]);
  });

  it('libraries.json has the library type code of the 9.2 rows', () => {
    expect(contract.cleanup.librariesErrors).toContain('library.type_unavailable');
    expect(contract.cleanup.errors).toContain('cleanup.rule.library_type_unavailable');
  });

  it('metadata.json and libraries.json have the cleanup codes they show', () => {
    expect(hasCodes(child(locale(language, 'metadata.json'), 'errors'), contract.cleanup.metadataErrors)).toEqual([]);
    expect(hasCodes(child(locale(language, 'libraries.json'), 'errors'), contract.cleanup.librariesErrors)).toEqual([]);
  });

  it('livetv.json holds exactly the Live TV codes and notices', () => {
    expect(contract.liveTv.notices).toContain('livetv.fillers_unavailable');
    expect(exactCodes(child(locale(language, 'livetv.json'), 'errors'), [...contract.liveTv.errors, ...contract.liveTv.notices])).toEqual([]);
  });

  it('player.json holds exactly the playback codes, notices and reasons', () => {
    const player = locale(language, 'player.json');
    const codes = [...contract.playback.errors, ...contract.playback.notices].map(stripPlayback);
    expect(exactKeys(child(child(player, 'errors'), 'playback'), codes)).toEqual([]);
    expect(exactKeys(child(child(player, 'playback'), 'reasons'), contract.playback.reasons)).toEqual([]);
  });

  it('requests.json holds exactly the media_request codes, the send notice, addon.data_deleted and the codes of snugshelf.arr', () => {
    const codes = [...contract.requests.errors, ...contract.requests.notices];
    expect(codes.every((code) => code.startsWith('media_request.') || code === 'addon.data_deleted')).toBe(true);
    expect(exactCodes(child(locale(language, 'requests.json'), 'errors'), [...codes, ...arrRequestCodes])).toEqual([]);
  });

  it('addons.json holds exactly the addon codes and notices, addon.data_deleted stays with requests.json', () => {
    const codes = [...contract.addons.errors, ...contract.addons.notices];
    expect(codes.every((code) => code.startsWith('addon.'))).toBe(true);
    expect(codes).not.toContain('addon.data_deleted');
    expect(contract.addons.notices).toEqual(expect.arrayContaining(['addon.load_failed', 'addon.awaiting_confirmation', 'addon.package_refused']));
    expect(exactCodes(child(locale(language, 'addons.json'), 'errors'), codes)).toEqual([]);
  });

  it('users.json has the user codes of the request rights', () => {
    expect(hasCodes(child(locale(language, 'users.json'), 'errors'), contract.users.errors)).toEqual([]);
  });
});

describe('cleanup vocabulary', () => {
  it('testVocabulary.json is the server answer', () => {
    expect(readJson('web/src/cleanup/testVocabulary.json')).toEqual(contract.cleanupVocabulary);
  });

  it('the cleanup area keeps no copy of the vocabulary outside tests', () => {
    expect(vocabularyCopies(cleanupSources(), contract.cleanupVocabulary)).toEqual([]);
  });
});

describe('the checks report what they guard', () => {
  const codes = ['cleanup.a', 'cleanup.rule.b'];
  const good: Json = { cleanup: { a: 'A', rule: { b: 'B' } } };

  it('exactCodes: complete set passes, missing, extra, empty and non-string texts fail', () => {
    expect(exactCodes(good, codes)).toEqual([]);
    expect(exactCodes({ cleanup: { a: 'A' } }, codes)).toEqual(['missing or empty: cleanup.rule.b', 'holds 1 texts, expected 2']);
    expect(exactCodes({ cleanup: { a: 'A', c: 'C', rule: { b: 'B' } } }, codes)).toEqual(['holds 3 texts, expected 2']);
    expect(exactCodes({ cleanup: { a: '', rule: { b: 'B' } } }, codes)).toEqual(['missing or empty: cleanup.a']);
    expect(exactCodes({ cleanup: { a: 1, rule: { b: 'B' } } }, codes)).toEqual(['missing or empty: cleanup.a']);
  });

  it('hasCodes: extra texts pass, a missing item.protected or arr code fails', () => {
    expect(hasCodes({ item: { protected: 'P' }, other: 'O' }, ['item.protected'])).toEqual([]);
    expect(hasCodes({ item: {} }, ['item.protected'])).toEqual(['missing or empty: item.protected']);
    expect(hasCodes({ arr: { unmonitor_pending: 'U' } }, ['arr.unmonitor_pending', 'arr.entry_not_found'])).toEqual([
      'missing or empty: arr.entry_not_found',
    ]);
  });

  it('exactKeys: flat keys with dots, missing and extra keys fail', () => {
    expect(exactKeys({ 'transcode.failed': 'T', x: 'X' }, ['transcode.failed', 'x'])).toEqual([]);
    expect(exactKeys({ x: 'X' }, ['x', 'y'])).toEqual(['missing: y']);
    expect(exactKeys({ x: 'X', z: 'Z' }, ['x'])).toEqual(['extra: z']);
    expect(exactKeys({ x: 'X' }, ['x', 'x'])).toEqual(['duplicate code: x']);
  });

  it('vocabularyCopies: three field names in quotes fail, value kinds and two names do not', () => {
    const vocabulary = {
      fields: [
        { field: 'a', valueKind: 'number' },
        { field: 'b', valueKind: 'number' },
        { field: 'c', valueKind: 'number' },
        { field: 'number', valueKind: 'number' },
      ],
    };
    expect(vocabularyCopies([{ name: 'x.ts', text: "'a' 'b' 'c'" }], vocabulary)).toEqual(['x.ts: a, b, c']);
    expect(vocabularyCopies([{ name: 'x.ts', text: "'a' 'b' 'number' \"c\"" }], vocabulary)).toEqual([]);
  });

  it('a drifted vocabulary differs from the fixture', () => {
    const drifted = structuredClone(contract.cleanupVocabulary);
    drifted.fields[0].field = 'renamed';
    expect(drifted).not.toEqual(contract.cleanupVocabulary);
  });
});
