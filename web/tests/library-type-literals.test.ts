// @vitest-environment node
// Work package m8-ext decision 7: the WebUI gates by the capabilities of GET /library-types, never by a library type
// name. The only names left are the drawable list, YouTube code, the Discover categories and the named query keys.
import { mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { dirname, join, relative, sep } from 'node:path';
import { fileURLToPath } from 'node:url';
import { afterAll, describe, expect, it } from 'vitest';

/** Library type names of the built-in types in single, double or back quotes. */
const literal = /(['"`])(movies|shows|clips|youtube)\1/;

/** Files allowed to name library types: the drawable list, YouTube code and the Discover categories. */
const exemptFiles = ['ui/libraries.ts', 'integrations/YouTubeSettings.tsx', 'routes/youtube.tsx'];
const exemptFolders = ['youtube/', 'discover/'];

/** Query key arrays whose first parts happen to be such a name (not a library type). */
const exemptLines: readonly { readonly file: string; readonly line: RegExp }[] = [
  { file: 'livetv/api.ts', line: /^\s*clipsPrefix: \['livetv', 'clips'\] as const,$/ },
  { file: 'livetv/api.ts', line: /^\s*clips: \(filter: ClipFilter\) => \['livetv', 'clips', filter\] as const,$/ },
  // Generated: the legacy Discover triple of listDiscoverLists (D169 (6)), a list category, not a library type.
  { file: 'api/schema.gen.ts', line: /^\s*DiscoverCategory: "movies" \| "shows" \| "anime";$/ },
];

const isSource = (name: string) => /\.tsx?$/.test(name) && !name.includes('.test.') && !name.startsWith('test');

function sources(root: string, dir = root): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) return entry.name === 'locales' ? [] : sources(root, path);
    return entry.isFile() && isSource(entry.name) ? [relative(root, path).split(sep).join('/')] : [];
  });
}

/** `file:line: text` of every library type literal outside the exemptions below `root`. */
export function libraryTypeLiterals(root: string): string[] {
  return sources(root)
    .filter((file) => !exemptFiles.includes(file) && !exemptFolders.some((folder) => file.startsWith(folder)))
    .flatMap((file) =>
      readFileSync(join(root, file), 'utf8')
        .split('\n')
        .map((text, index) => ({ text, index }))
        .filter(({ text }) => literal.test(text) && !exemptLines.some((e) => e.file === file && e.line.test(text)))
        .map(({ text, index }) => `${file}:${String(index + 1)}: ${text.trim()}`),
    );
}

const src = join(dirname(fileURLToPath(import.meta.url)), '..', 'src');

describe('library type names in web/src', () => {
  it('are only in the drawable list, YouTube code, Discover and the named query keys', () => {
    expect(libraryTypeLiterals(src)).toEqual([]);
  });

  it('the scan sees the files it guards', () => {
    const scanned = sources(src);
    expect(scanned).toContain('pages/libraries.tsx');
    expect(scanned).toContain('livetv/api.ts');
    expect(scanned).not.toContain('ui/libraries.test.ts');
    expect(scanned).not.toContain('ui/testLibraryTypes.ts');
  });
});

describe('the scan reports what it guards (negative control)', () => {
  const root = mkdtempSync(join(tmpdir(), 'snugshelf-literals-'));
  const write = (file: string, text: string) => {
    mkdirSync(dirname(join(root, file)), { recursive: true });
    writeFileSync(join(root, file), text);
  };
  write('pages/gate.tsx', "export const movies = (type: string) => type === 'movies';\n");
  write('browse/other.ts', 'const a = "shows";\nconst b = `clips`;\nconst ok = "movie";\n');
  write('livetv/api.ts', "  clipsPrefix: ['livetv', 'clips'] as const,\n  other: ['livetv', 'clips', 'x'],\n");
  write('ui/libraries.ts', "export const list = ['movies', 'shows'];\n");
  write('youtube/api.ts', "const key = ['youtube'];\n");
  write('discover/discover.ts', "const c = 'movies';\n");
  write('pages/gate.test.tsx', "expect(type).toBe('movies');\n");
  write('cleanup/testData.ts', "const type = 'shows';\n");
  write('i18n/locales/en/x.ts', "const type = 'clips';\n");

  afterAll(() => {
    rmSync(root, { recursive: true, force: true });
  });

  it('finds a type gate, every quote style and an unnamed query key, and skips the exemptions', () => {
    expect(libraryTypeLiterals(root).sort()).toEqual([
      'browse/other.ts:1: const a = "shows";',
      'browse/other.ts:2: const b = `clips`;',
      "livetv/api.ts:2: other: ['livetv', 'clips', 'x'],",
      "pages/gate.tsx:1: export const movies = (type: string) => type === 'movies';",
    ]);
  });
});
