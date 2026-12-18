# Discover details, trailers, item extras (Feedback I T2, D155)

- **Trailer languages:** `Providers/TmdbClient.DiscoverDetails.cs` `TrailerLanguages.Of(audioLang, serverLanguage)` = the
  viewer's `PlaybackPrefs.audioLang` (ISO 639-2/B mapped to 639-1 when it maps), then the server language, then `en`,
  distinct. TMDB call with `include_video_language=<sorted set>,null`; the original language is only known from the answer,
  so when it is not in the set a second call `/{movie|tv}/{id}/videos?include_video_language=<orig>` follows.
  `TrailerLanguages.Rank`: position in the list (original language appended), unknown languages next, no language last;
  then official first, newest first, at most 10. `ViewerLanguages` reads the viewer's set.
- **Shared cache:** `TitleDetailsCache` (`ITitleDetailsCache`, 30 min) keyed by kind, TMDB id, language, region and the
  sorted language set; ranking runs per viewer after the cache, so viewers with the same set share one TMDB call.
  `DiscoverService.Details.cs` uses it, `GalleryOf` is shared with the item extras.
- **Item extras:** `Items/ItemExtras.cs` (`ItemExtrasService`, `ItemExtrasView`) behind `GET /items/{id}/extras`
  (`getItemExtras`): only items the viewer sees (`VisibleItemsFor`, else 404 `item.not_found`); seasons, episodes, items
  without a TMDB id, no TMDB key or a TMDB failure give an empty 200 (logged, never 500). Ranked trailers, signed gallery,
  TMDB rating.
- **Web:** one detail layout for library and Discover titles in `web/src/detail/` (see `web/src/item/CLAUDE.md`).
- **Tests:** `Metadata.Tests/TmdbTitleDetailsTests` (ranking, second call), `IntegrationTests` `DiscoverDetailsTests`
  (shared call per language set), `ItemExtrasTests` (extras, outage and missing key).

## Requests: titles, availability, auto watchlist (M7, plan `m7-requests` T4, D146)
- `Discover/DiscoverTitles` (`IDiscoverTitles`): `TmdbClient.GetTitleAsync` (detail with `seasons`, `external_ids` tvdb for shows, genres and original language for the anime rule) and `GetAiredEpisodesAsync` (season detail, episodes with air date <= today; a season with air date in the future, none or 0 episodes needs no call). Server language, both cached 30 min in memory like the Discover lists. Bad id 400 `discover.id_invalid`, 404 `discover.not_found`, TMDB down 503 `metadata.provider_unavailable`.
- `Discover/LocalTitles.ReadAsync`: presence of many titles with a fixed query set (top items by tmdb id, movie versions, episodes, episode versions; episodes and their versions join the `VisibleItemsFor` query instead of id lists), duplicates in several libraries merged per (season, episode); `OpenRequestsAsync` reads open requests of any user. `LocalTitle.Presence`: movie by any version, show with aired episodes per listed season (exact rule, title full only when every listed season is), without them the card rule. 4K = `VideoQuality.Is4K`, a version without dimensions is standard.
- Held titles (D148): `DiscoverService` reads them with `Data/Requests/ArrLibraryQueries` (cards and wishes by TMDB id via `HeldAsync`, the detail also by TVDB id via `HeldForTitleAsync`) and passes them to `DiscoverStates` (required `held`; per season only rows whose seasons contain it). Host tests seed `ArrLibraryEntry` rows directly; hosts with request targets freeze the library sync.
- `Discover/DiscoverStates` (pure): card state, and for `GET /discover/{kind}/{catalogueId}` the title over seasons > 0 with aired episodes plus each season with only the requests that list it. Shared instance rule and precedence come from Core `RequestAvailability.Of`.
- `DiscoverService`: `DiscoverEntry.Availability` on list pages and wishes (test `A_discover_page_of_30_titles_runs_as_many_queries_as_a_page_of_3`), `TitleAsync` (detail with `RequestRightsView`: rights from `RequestRights` with the effective role, quota remaining from the user's requests, default request target per quality), and `IWatchlistWriter.AddAsync` on the D127 paths (item mark or wish, an existing one stays). Public `AnnotateAsync` (itemId, watchlist, availability, signed poster) is the one annotation for lists, details and person titles.
- Discover details (D149): `Providers/TmdbClient.DiscoverDetails.cs` (one call with images, videos, credits, certifications, translations), `Discover/DiscoverService.Details.cs` (`DetailsAsync`, 30 min cache, adult -> 404), `Discover/DiscoverPeople.cs` (insert missing people by TMDB key in `ProviderKey`, stamp `CatalogueSeenAt` at most once a day, race -> re-read and row-by-row insert). Image sizes per kind in `Images/CandidatePosters` (`tmdb-discover:<size>:<path>`, `size=` in the URL), byte-bounded cache `Images/TmdbImageCache` (32 MiB, no entry above 4 MiB). Person titles: `Providers/TmdbClient.PersonCredits.cs`, served by `People/PersonService.TitlesAsync` (details in `People/CLAUDE.md`). Housekeeping keeps credit-less people seen by Discover for 30 days (`HousekeepingPeriods.DiscoverPeople`).
- `Discover/RequestAvailabilityCheck` (`IRequestAvailabilityCheck`): a `null` viewer is the system view `VisibleItemsFor(ItemViewer.Admin(Guid.Empty))` (every library not being deleted), so it needs no row in `ItemVisibilityTests`.
- Registered in `MetadataModule` together with `IDiscoverPosterUrls` (`Discover/DiscoverPosterUrls`, poster URL signing for the request views of Integrations), `IRequestDownloads` comes from Integrations. Tests `Metadata.Tests/DiscoverStatesTests`, `DiscoverTitleTmdbTests`, `IntegrationTests/Metadata/DiscoverTests` (both providers).
