// @vitest-environment node
// Work package m8-ext-metadata-catalogue, acceptance criterion 11: catalogue lists, episode orderings and match providers
// come from the API (`listDiscoverLists`, `listMetadataProviders`), so no TMDB knowledge stays in the WebUI.
import { mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, relative, sep } from 'node:path';
import { fileURLToPath } from 'node:url';
import { afterAll, describe, expect, it } from 'vitest';

/** What the scan looks for, each with the reason it names in a finding. */
const rules: readonly { readonly name: string; readonly pattern: RegExp }[] = [
  { name: 'TMDB list key', pattern: /\b(movies|shows|anime)\.[a-z0-9-]+\.(movie|series)\b/ },
  { name: 'TMDB ordering', pattern: /\btmdb\.aired\b/ },
  { name: 'match provider list', pattern: /(['"`])(tmdb|imdb|tvdb)\1\s*[,|]\s*(['"`])(tmdb|imdb|tvdb)\3/ },
];

/** Generated from the OpenAPI document (its descriptions name TMDB examples); test data files start with `test`. */
const exemptFiles = ['api/schema.gen.ts'];

const isSource = (name: string) => /\.tsx?$/.test(name) && !name.includes('.test.') && !name.startsWith('test');

function sources(root: string, dir = root): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) return sources(root, path);
    return entry.isFile() && isSource(entry.name) ? [relative(root, path).split(sep).join('/')] : [];
  });
}

/** `file:line: rule: text` of every hard-coded provider literal below `root`. */
export function providerLiterals(root: string): string[] {
  return sources(root)
    .filter((file) => !exemptFiles.includes(file))
    .flatMap((file) =>
      readFileSync(join(root, file), 'utf8')
        .split('\n')
        .flatMap((text, index) =>
          rules.filter((rule) => rule.pattern.test(text)).map((rule) => `${file}:${String(index + 1)}: ${rule.name}: ${text.trim()}`),
        ),
    );
}

const src = join(dirname(fileURLToPath(import.meta.url)), '..', 'src');

describe('provider literals in web/src', () => {
  it('has no hard-coded TMDB list key, TMDB ordering or match provider list', () => {
    expect(providerLiterals(src)).toEqual([]);
  });

  it('the scan sees the files that once held them and skips generated and test files', () => {
    const scanned = sources(src);
    expect(scanned).toEqual(expect.arrayContaining(['discover/catalogueLists.ts', 'item-edit/ItemEditor.tsx', 'metadata/FixMatchDialog.tsx', 'ui/libraries.ts']));
    expect(scanned).toContain('api/schema.gen.ts');
    expect(scanned).not.toContain('discover/testCatalogueLists.ts');
    expect(scanned).not.toContain('ui/testLibraryTypes.ts');
    expect(scanned).not.toContain('library/library.test.tsx');
  });
});

describe('the scan reports what it guards (negative control)', () => {
  const root = mkdtempSync(join(tmpdir(), 'snugshelf-provider-literals-'));
  const write = (file: string, text: string) => {
    mkdirSync(dirname(join(root, file)), { recursive: true });
    writeFileSync(join(root, file), text);
  };
  write('discover/lists.ts', "const a = 'movies.now-playing.movie';\nconst b = `anime.current-season.series`;\nconst ok = 'movies.trending';\n");
  write('item-edit/Editor.tsx', "export const orderings = ['tmdb.aired', 'file'] as const;\n");
  write('metadata/Fix.tsx', "const providers = ['tmdb', 'imdb', 'tvdb'];\ntype P = \"imdb\" | \"tvdb\";\nconst one = 'tmdb';\n");
  write('api/schema.gen.ts', '/** e.g. movies.trending.movie or tmdb.aired */\n');
  write('discover/testLists.ts', "const key = 'shows.on-the-air.series';\n");
  write('metadata/fix.test.tsx', "expect(keys).toEqual(['tmdb', 'imdb', 'tvdb']);\n");

  afterAll(() => {
    rmSync(root, { recursive: true, force: true });
  });

  it('finds every rule in every quote style and skips generated and test files', () => {
    expect(providerLiterals(root).sort()).toEqual([
      "discover/lists.ts:1: TMDB list key: const a = 'movies.now-playing.movie';",
      'discover/lists.ts:2: TMDB list key: const b = `anime.current-season.series`;',
      "item-edit/Editor.tsx:1: TMDB ordering: export const orderings = ['tmdb.aired', 'file'] as const;",
      "metadata/Fix.tsx:1: match provider list: const providers = ['tmdb', 'imdb', 'tvdb'];",
      'metadata/Fix.tsx:2: match provider list: type P = "imdb" | "tvdb";',
    ]);
  });
});
