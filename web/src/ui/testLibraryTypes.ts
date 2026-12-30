import type { MetadataProviderView } from '../metadata/providers';
import type { LibraryTypeView } from './libraries';

type Kind = LibraryTypeView['kinds'][number];

const kind = (name: string, role: Kind['role'], flags: string[], contentKind: Kind['contentKind'] = null, engine: string | null = null): Kind => ({
  name,
  role,
  flags,
  contentKind,
  engine,
});

/** The answer of `GET /library-types` of a server as shipped (server `LibraryTypeListing`, English labels). */
export const builtInLibraryTypes: LibraryTypeView[] = [
  {
    name: 'movies',
    defaultMetadataProviders: ['nfo', 'tmdb'],
    addonId: 'snugshelf.video',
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
    defaultMetadataProviders: ['nfo', 'tmdb'],
    addonId: 'snugshelf.video',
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
    defaultMetadataProviders: [],
    addonId: 'snugshelf.video',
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
    defaultMetadataProviders: [],
    addonId: 'snugshelf.youtube',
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
  defaultMetadataProviders: ['bookdb'],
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

/** The answer of `GET /metadata-providers` for the first-party addons (TMDB with a key), English labels. */
export const builtInMetadataProviders: MetadataProviderView[] = [
  {
    id: 'nfo',
    addonId: 'snugshelf.nfo',
    label: 'NFO files',
    kinds: ['movie', 'show', 'season', 'episode'],
    identityKeys: [],
    search: false,
    orderings: [],
    imageSizes: [],
    active: true,
  },
  {
    id: 'tmdb',
    addonId: 'snugshelf.tmdb',
    label: 'TMDB',
    kinds: ['movie', 'show'],
    identityKeys: ['tmdb', 'imdb', 'tvdb'],
    search: true,
    orderings: [{ value: 'tmdb.aired', label: 'TMDB, aired order' }],
    imageSizes: ['w185', 'w780'],
    active: true,
  },
];

/** The metadata provider of the fixture addon `org.example.books`. */
export const bookdbMetadataProvider: MetadataProviderView = {
  id: 'bookdb',
  addonId: 'org.example.books',
  label: 'BookDB',
  kinds: ['book-series', 'book', 'booklet'],
  identityKeys: ['bookdb'],
  search: true,
  orderings: [{ value: 'bookdb.volume', label: 'BookDB, by volume' }],
  imageSizes: [],
  active: true,
};

/** Every metadata provider of a server with the books addon, in registry order. */
export const allMetadataProviders: MetadataProviderView[] = [...builtInMetadataProviders, bookdbMetadataProvider];

/** Types by name, as `useLibraryTypes` holds them. */
export const libraryTypesByName = (types: readonly LibraryTypeView[] = allLibraryTypes): ReadonlyMap<string, LibraryTypeView> =>
  new Map(types.map((t) => [t.name, t]));

const answer = (body: unknown) => Promise.resolve(new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } }));

/**
 * Test fetch that answers `GET /library-types` with `types` and `GET /metadata-providers` with `providers` and passes
 * every other request to `fetch`, so a fake API of a test needs no route of its own for them.
 */
export function withLibraryTypes(
  fetch: (request: Request) => Promise<Response>,
  types: readonly LibraryTypeView[] = allLibraryTypes,
  providers: readonly MetadataProviderView[] = allMetadataProviders,
): (request: Request) => Promise<Response> {
  return (request: Request) => {
    const path = new URL(request.url).pathname;
    if (path.endsWith('/api/v1/library-types')) return answer({ types });
    if (path.endsWith('/api/v1/metadata-providers')) return answer({ providers });
    return fetch(request);
  };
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
