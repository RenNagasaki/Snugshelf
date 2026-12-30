# CLAUDE.md: first-party addon `snugshelf.tmdb` (`src/Snugshelf.Addons.Tmdb`)

Metadata and catalogue provider `tmdb`, the AniList current season and its id mapping (D179). Contract: `src/Snugshelf.Addons.Abstractions/CLAUDE.md`; rules every first-party addon follows (references, packing, lock file): `src/Snugshelf.Addons.Video/CLAUDE.md`.

## Rules

- References only `Snugshelf.Addons.Abstractions`; contract `>=1.9 <2`; `storeSchemaVersion` 0 (the mapping rows can always be loaded again).
- Stored or public names never change: provider id, identity keys `tmdb`/`imdb`/`tvdb`, ordering `tmdb.aired`, list keys `<category>.<list>.<kind>`, image keys. The core keeps the ones it needs while the addon is off in `ReservedProviders`; the legacy list triple lives in `Snugshelf.Metadata/Discover/LegacyDiscoverLists.cs`.
- Key: setting `api-key` (v3 key, or v4 read token as bearer); the host fills it from `Metadata:TmdbApiKey(_FILE)` when it is empty. It never appears in a log, an answer or an exception text. Without a key both providers are inactive.
- Every network call has a budget shorter than the host's limit (`TmdbBudget`: refresh 28 of 30 s, request 4.5 of 5, list 14 of 15, aired episodes 9 of 10) and ends as `ProviderUnavailableException`. A call that runs into the host's limit would be an `addon.handler_failed`.
- Up to three tries, 15 s each, on 429 and 5xx (first wait `retry-delay`, default 1 s, or `Retry-After` up to 10 s).
- A body that is not the expected JSON is an outage. Images: at most 10 MiB, no redirects (the host's client `images` follows none and checks the address).

## Layout

| Folder | Holds |
|---|---|
| `Client/` | `TmdbClient` (partial per area), budgets, languages (English fallback, `original_language` to ISO 639-1), `TmdbImages` (person photos `h632`), registration of the clients `tmdb`, `images` |
| `Metadata/` | `TmdbMetadataProvider`: movie and show, ordering `aired`, search |
| `Catalogue/` | `TmdbCatalogueProvider`, `TmdbCatalogueLists` (26 lists, the order is the order of the views), `TmdbAiredSeasons` (4 seasons at once, finished ones kept 30 min, so a long series succeeds at the latest on a later try) |
| `Anime/` | AniList client, current season, mapping job, store and timer |

## Anime

- **AniList** (client `anilist`): GraphQL, type ANIME, not adult, one season by popularity, up to 4 pages of 50, each at most 4 MiB and 20 s. At `X-RateLimit-Remaining: 0` paging stops with what it has; a 429 blocks every call for its `Retry-After` (default 1 min).
- **Seasons** (`AnimeSeasons`): January and February WINTER, then three months each; December is WINTER of the next year.
- **Current season** (`AnimeCurrentSeason`): one load per season and language, shared by all waiting requests, runs on for up to 3 min after a request gave up (503) and is kept 6 h, 10 min when no mapping was loaded; failures are not kept. Each entry through the mapping first, else a title search (English, then romaji, exact start year; `MOVIE` a movie, `TV`, `TV_SHORT`, `ONA` a show, other formats only through the mapping). Unmatched entries are dropped, duplicates merged in AniList order.
- **Mapping** (job and timer `anime-mapping`): Fribb `anime-list-full.json`, at most 64 MiB and 5 min. Stored are only the pairs AniList id to TMDB title, in 16 global rows `anime-mapping/<0..f>` plus `anime-mapping-loaded`, all in one transaction. `themoviedb_id` is `{ "tv": n }` or `{ "movie": [n, ...] }` (first id); a plain number has no kind. A failed, broken or empty download keeps the rows and fails with `snugshelf.tmdb.download_failed`. The timer runs hourly, first after 2 min, and only starts the job when a library has `Anime` on and the rows are older than a day. The folder `{Paths:Cache}/anime` of older images is neither read nor deleted.
- **On the air, airing today:** TMDB has no anime filter there, so they are rebuilt on `discover/tv` (genre 16, original language `ja`, `air_date` window, `timezone` from `CatalogueListQuery.TimeZone`).

## Tests

`tests/Snugshelf.Addons.Tmdb.Tests` (recorded answers, exact paths, budgets, key never in a message); with the real package `IntegrationTests/Metadata/TmdbAddonTests`, `Addons/TmdbNfoUpgrade`, `Addons/TmdbNfoUnavailable`. Host tests cannot replace a service inside the addon: the seam is the named client `addon:snugshelf.tmdb:<name>`.
