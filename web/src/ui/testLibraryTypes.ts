import type { LibraryTypeView } from './libraries';

type Kind = LibraryTypeView['kinds'][number];

const kind = (name: string, role: Kind['role'], flags: string[], contentKind: Kind['contentKind'] = null, engine: string | null = null): Kind => ({
  name,
  role,
  flags,
  contentKind,
  engine,
});

/** The answer of `GET /library-types` for the built-in types (server `LibraryTypeListing`, English labels). */
export const builtInLibraryTypes: LibraryTypeView[] = [
  {
    name: 'movies',
    addonId: null,
    label: 'Movies',
    hasFolders: true,
    hasItems: true,
    listed: true,
    fillerCapable: false,
    series: false,
    contentKind: 'movie',
    kinds: [kind('movie', 'standalone', ['progress', 'listed'], 'movie', 'video-player')],
  },
  {
    name: 'shows',
    addonId: null,
    label: 'Shows',
    hasFolders: true,
    hasItems: true,
    listed: true,
    fillerCapable: false,
    series: true,
    contentKind: 'series',
    kinds: [
      kind('show', 'series', ['listed'], 'series'),
      kind('season', 'seriesGroup', ['listed']),
      kind('episode', 'seriesEntry', ['progress', 'listed'], null, 'video-player'),
    ],
  },
  {
    name: 'clips',
    addonId: null,
    label: 'Filler',
    hasFolders: true,
    hasItems: true,
    listed: false,
    fillerCapable: true,
    series: false,
    contentKind: null,
    kinds: [kind('clip', 'standalone', ['fillerCapable'], null, 'video-player')],
  },
  {
    name: 'youtube',
    addonId: null,
    label: 'YouTube',
    hasFolders: false,
    hasItems: false,
    listed: false,
    fillerCapable: false,
    series: false,
    contentKind: null,
    kinds: [],
  },
];

/** The library type of the fixture addon `org.example.books`: listed, a series, no page in this WebUI. */
export const booksLibraryType: LibraryTypeView = {
  name: 'books',
  addonId: 'org.example.books',
  label: 'Books',
  hasFolders: true,
  hasItems: true,
  listed: true,
  fillerCapable: false,
  series: true,
  contentKind: null,
  kinds: [
    kind('book-series', 'series', ['listed']),
    kind('book-volume', 'seriesGroup', ['listed']),
    kind('book', 'seriesEntry', ['progress', 'listed'], null, 'page-reader'),
    kind('booklet', 'standalone', ['progress', 'listed'], null, 'page-reader'),
  ],
};

/** Every type of a server with the books addon, in registry order. */
export const allLibraryTypes: LibraryTypeView[] = [...builtInLibraryTypes, booksLibraryType];

/** Types by name, as `useLibraryTypes` holds them. */
export const libraryTypesByName = (types: readonly LibraryTypeView[] = allLibraryTypes): ReadonlyMap<string, LibraryTypeView> =>
  new Map(types.map((t) => [t.name, t]));

/**
 * Test fetch that answers `GET /library-types` with `types` and passes every other request to `fetch`, so a fake API
 * of a test needs no route of its own for the library types.
 */
export function withLibraryTypes(
  fetch: (request: Request) => Promise<Response>,
  types: readonly LibraryTypeView[] = allLibraryTypes,
): (request: Request) => Promise<Response> {
  return (request: Request) =>
    new URL(request.url).pathname.endsWith('/api/v1/library-types')
      ? Promise.resolve(new Response(JSON.stringify({ types }), { status: 200, headers: { 'Content-Type': 'application/json' } }))
      : fetch(request);
}

/** Like `withLibraryTypes`, and `GET /libraries` answers `libraries` (for fakes that answer every path the same way). */
export function withLibraryApi(
  fetch: (request: Request) => Promise<Response>,
  libraries: readonly unknown[] = [],
  types: readonly LibraryTypeView[] = allLibraryTypes,
): (request: Request) => Promise<Response> {
  return withLibraryTypes(
    (request: Request) =>
      request.method === 'GET' && new URL(request.url).pathname.endsWith('/api/v1/libraries')
        ? Promise.resolve(new Response(JSON.stringify(libraries), { status: 200, headers: { 'Content-Type': 'application/json' } }))
        : fetch(request),
    types,
  );
}
