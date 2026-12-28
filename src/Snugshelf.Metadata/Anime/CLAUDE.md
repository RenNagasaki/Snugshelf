# Anime: current season, id mapping, anime Discover lists (Feedback I T13, D155 (j))

- **AniList** (`AniListClient`, named client `anilist`): `POST` GraphQL, type ANIME, not adult, one season sorted by
  popularity, up to `MaxPages` 4 pages of 50 (answer at most 4 MiB). Rate limit from `X-RateLimit-*`: at `Remaining: 0`
  paging stops with what it has and no call goes out before `X-RateLimit-Reset`; a 429 blocks every call for its
  `Retry-After` (default 1 min) and fails this one with `AniListUnavailableException`.
- **Seasons** (`AnimeSeasons.Current`): January and February WINTER, then three months per season; December is WINTER of
  the next year. Library setting `Anime` (`AnimeLibrarySetting`, only JSON `true` is on), validated by
  `Snugshelf.Addons.Video/Types/AnimeSettingsValidator` (bool, movies and shows only), never filtered in SQL.
- **Fribb mapping** (`AnimeMappingStore`): `anime-list-full.json` under `{Paths:Cache}/anime/`. Only a file that parses as
  a JSON array with at least one TMDB id replaces the stored one (temp file, then move), so a failed or broken download
  keeps the last good file. `themoviedb_id` is `{ "tv": n }` or `{ "movie": [n, ...] }` (first id); a plain number has no
  kind. The parsed map stays in memory until the file changes.
- **Job `anime-mapping`** (`AnimeMappingJob`, named client `anime-mapping`): downloads the file from GitHub raw (at most
  64 MiB, also without a length header), fails with `metadata.provider_unavailable`. `AnimeMappingScheduler` checks
  hourly and enqueues the job only while a library has Anime on, the file is missing or older than a day and no such job
  waits or runs. Registered by `AnimeServices` (from `MetadataModule`).
- **Current season** (`AnimeSeasonService`, list `currentSeason`): per season and language cached 6 h (failures are not
  cached), one page. Each entry through the mapping first, else a TMDB search (`TmdbClient.SearchExactAsync`) for the
  English, then the romaji title with the exact start year (`MOVIE` a movie; `TV`, `TV_SHORT`, `ONA` a show; other
  formats only through the mapping). Unmatched entries are dropped, duplicates merged by (kind, TMDB id) in AniList
  order. Served as the TMDB catalogue lists `anime.current-season.series|movie` (`TmdbCatalogueProvider.ListAsync`, D169
  (6)); AniList or TMDB failing gives 503 `metadata.provider_unavailable` through `ProviderUnavailableException`.
- **Anime on the air and airing today** (`Providers/TmdbClient.Discover.cs` `DiscoverPath`, kind show only; movies get an
  empty page): TMDB has no anime filter on `tv/on_the_air`/`tv/airing_today`, so they are rebuilt on `discover/tv` with
  the anime filter (genre 16, original language `ja`): `onTheAir` = `air_date` today to today + 7, `airingToday` =
  `air_date` today to today with `timezone=<Server:TimeZone>`, today being that zone's day (`TmdbClient.TodayIn`). The
  Discover cache key of every list holds the server zone and its day (`DiscoverService.CacheKey`).
- **Tests:** `Metadata.Tests/Anime` (recorded AniList answers incl. 429 with `Retry-After`, mapping fixtures),
  `Metadata.Tests/DiscoverPathTests` (exact paths, zone day), `IntegrationTests/Home/LibraryBrowseTests` (both providers).
