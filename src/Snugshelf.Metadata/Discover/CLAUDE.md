# Discover details, trailers, item extras (Feedback I T2, D155)

- **Trailer languages:** `Discover/TrailerLanguages.cs` (neutral, over `CatalogueVideo`) `TrailerLanguages.Of(audioLang, serverLanguage)` = the
  viewer's `PlaybackPrefs.audioLang` (ISO 639-2/B mapped to 639-1 when it maps), then the server language, then `en`,
  distinct. TMDB call with `include_video_language=<sorted set>,null`; the original language is only known from the answer,
  so when it is not in the set a second call `/{movie|tv}/{id}/videos?include_video_language=<orig>` follows.
  `TrailerLanguages.Rank`: position in the list (original language appended), unknown languages next, no language last;
  then official first, newest first, at most 10. `ViewerLanguages` reads the viewer's set.
- **Shared cache:** `TitleDetailsCache` (`ITitleDetailsCache`, 30 min, 300 entries) keyed by provider, content kind, key,
  language, region and the sorted language set; ranking runs per viewer after the cache, so viewers with the same set share one TMDB call.
  `DiscoverService.Details.cs` uses it, `GalleryOf` is shared with the item extras.
- **Item extras:** `Items/ItemExtras.cs` (`ItemExtrasService`, `ItemExtrasView`) behind `GET /items/{id}/extras`
  (`getItemExtras`): only items the viewer sees (`VisibleItemsFor`, else 404 `item.not_found`); seasons, episodes, items
  without a catalogue id (`ICatalogueProviderRegistry.CatalogueIdOf`), a provider that is not active or fails give an
  empty 200 (logged, never 500). Ranked trailers, gallery signed per provider, the provider's rating.
- **Web:** one detail layout for library and Discover titles in `web/src/detail/` (see `web/src/item/CLAUDE.md`).
- **Tests:** `Metadata.Tests/TmdbTitleDetailsTests` (ranking, second call), `IntegrationTests` `DiscoverDetailsTests`
  (shared call per language set), `ItemExtrasTests` (extras, outage and missing key).

## Requests: titles, availability, auto watchlist (M7, plan `m7-requests` T4, D146)
- `Discover/DiscoverTitles` (`IDiscoverTitles`): the title's provider via `CatalogueAccess.ResolveAsync`, `GetTitleAsync` (seasons, `AlternateIds` such as tvdb, `IsAnime`) and `GetAiredEpisodesAsync(From = MinValue, To = today)` grouped per season (only when a season has started). Server language, both cached 30 min in memory like the Discover lists. Bad id 400 `discover.id_invalid`, no active provider 409 `feature.unavailable`, unknown or inactive provider 404 `discover.not_found`, provider down 503 `metadata.provider_unavailable`.
- `Discover/LocalTitles.ReadAsync`: presence of many titles with a fixed query set (top items by tmdb id, movie versions, episodes, episode versions; episodes and their versions join the `VisibleItemsFor` query instead of id lists), duplicates in several libraries merged per (season, episode); `OpenRequestsAsync` reads open requests of any user. `LocalTitle.Presence`: movie by any version, show with aired episodes per listed season (exact rule, title full only when every listed season is), without them the card rule. 4K = `VideoQuality.Is4K`, a version without dimensions is standard.
- Held titles (D148, decision 7 of `m8-ext-requests-managers`): `DiscoverService` reads them through Core `IHeldTitles` (implemented by `Integrations/Requests/HeldTitles`, registered with `AddHeldTitles()`): cards and wishes via `HeldAsync` (catalogue id only), the detail via `HeldForTitleAsync` with the title's alternate ids. Only holdings of active request-backend services count; an alternate id matches only for a provider the service's backend declares for the content kind; the quality is the backend's `HoldingQuality`; lists are ordered by entry key (ordinal), then service id. The row queries are `Data/Requests/HoldingQueries` (`ExternalHoldingCatalogueId` rows, D167). `DiscoverStates` takes them as required `held` (per season only rows whose seasons contain it). Host tests seed `ExternalHolding` rows directly (`Arr/ArrRows`); hosts with request targets freeze the library sync.
- `Discover/DiscoverStates` (pure): card state, and for `GET /discover/{kind}/{catalogueId}` the title over seasons > 0 with aired episodes plus each season with only the requests that list it. Shared instance rule and precedence come from Core `RequestAvailability.Of`.
- `DiscoverService`: `DiscoverEntry.Availability` on list pages and wishes (test `A_discover_page_of_30_titles_runs_as_many_queries_as_a_page_of_3`), `TitleAsync` (detail with `RequestRightsView`: rights from `RequestRights` with the effective role, quota remaining from the user's requests, default request target per (content kind, quality) across services), and `IWatchlistWriter.AddAsync` on the D127 paths (item mark or wish, an existing one stays). Public `AnnotateAsync` (itemId, watchlist, availability, signed poster) is the one annotation for lists, details and person titles.
- Discover details (D149): `Providers/TmdbClient.DiscoverDetails.cs` (one call with images, videos, credits, certifications, translations), `Discover/DiscoverService.Details.cs` (`DetailsAsync` over `ICatalogueProvider.GetTitleDetailsAsync`, 30 min cache, adult -> 404), `Discover/DiscoverPeople.cs` (insert missing people by (title provider, person key) in `ProviderId`/`ProviderKey`, stamp `CatalogueSeenAt` at most once a day, race -> re-read and row-by-row insert). Image sizes per kind in `Images/CandidatePosters` (`tmdb-discover:<size>:<path>`, `size=` in the URL), byte-bounded cache `Images/TmdbImageCache` (32 MiB, no entry above 4 MiB). Person titles: `Providers/TmdbClient.PersonCredits.cs`, served by `People/PersonService.TitlesAsync` (details in `People/CLAUDE.md`). Housekeeping keeps credit-less people seen by Discover for 30 days (`HousekeepingPeriods.DiscoverPeople`).
- `Discover/RequestAvailabilityCheck` (`IRequestAvailabilityCheck`): a `null` viewer is the system view `VisibleItemsFor(ItemViewer.Admin(Guid.Empty))` (every library not being deleted), so it needs no row in `ItemVisibilityTests`.
- Registered in `MetadataModule` together with `IDiscoverPosterUrls` (`Discover/DiscoverPosterUrls`, poster URL signing for the request views of Integrations), `IRequestDownloads` comes from Integrations. Tests `Metadata.Tests/DiscoverStatesTests`, `DiscoverTitleTmdbTests`, `IntegrationTests/Metadata/DiscoverTests` (both providers).

## Catalogue providers (D169 (5), (6), (10), (11), plan `m8-ext-metadata-catalogue` T3)
- Every Discover-backed operation asks `ICatalogueProvider`s through `Discover/CatalogueProviderAccess.cs`:
  `CatalogueAccess` (registry, `ICatalogueProviders`, snapshots) with the refusals `FeatureOff` (409 `feature.unavailable`
  = `CatalogueErrors.FeatureUnavailable`, kept equal to `AddonErrors.FeatureUnavailable` by `Server.Tests`), `NotFound`
  (404), `Invalid` (400), `Unavailable` (503). Order: malformed id 400, no active provider at all 409, provider of the id
  not registered or not active 404. `CatalogueContent` maps `DiscoverKind` and content kinds, `RegionOf`, `Passes`
  (library condition, absent setting = false).
- Built-in `tmdb`: `Providers/Tmdb/TmdbCatalogueProvider.cs` (`IBuiltInCatalogueProvider`, active with a client, key rule
  `IsTmdbKey`, `TmdbUnavailableException`/`AniListUnavailableException` -> `ProviderUnavailableException`, `Images` null
  because `/images/tmdb/` serves them) and `TmdbCatalogueProvider.Lists.cs` (`TmdbCatalogueLists`: the one table from the
  legacy triple to the key `<category>.<list>.<kind>`, groups movies/shows/anime, `Anime` library condition; the order is
  the order of the views). Registered in `CatalogueProviderServices.cs`.
- `DiscoverService`: `ListsAsync` (active providers in registry order), `ListAsync(provider, key, page)` (cache per
  provider, list, page, language, server zone and day; `MaxPage` 500), the legacy `ListAsync(category, list, kind)` maps
  through `TmdbCatalogueLists.KeyOf` (an unmapped triple answers an empty page), `LegacyOf` for `listDiscoverLists`,
  `TryParseTitle`. `DiscoverFound` is the neutral list entry; wishes and posters are signed per provider.
- Requests: a title is requestable when an active request backend serves its catalogue provider and content kind
  (`Core/Requests` `RequestableTitles`, `DiscoverTitleView.Requestable`); the views drop the request action otherwise.
- `Notifications/EpisodeAirCheckJob`: watchers per catalogue id of every registered provider (shows by external ids,
  wishes), `GetAiredEpisodesAsync(window)`, specials filtered out here; dedupe `aired:<key>:<s>x<e>` + `tmdbId` for TMDB
  (unchanged), `aired:<provider>:<key>:<s>x<e>` + `catalogueId` otherwise; no active provider: counter `catalogue-missing`,
  the date moves on.
- Tests: `IntegrationTests/Catalogue/CatalogueProviderTests` (bookdb lists, titles, details, wish, person titles, similar,
  no request, provider groups in `discover`, Stoebern rule, the 9.2 row).

## Problem texts (D173)
- `CatalogueRefusal` carries a `ProblemText` (`FeatureOff` -> `problems.feature.unavailable.catalogue_off`, `NotFound` -> `problems.discover.not_found.not_served`, `Unavailable` -> `problems.metadata.provider_unavailable.discover_catalogue`; `Invalid` keeps the default); every `Fail` helper (Discover, `DiscoverTitles`, people, similar) forwards it, so `RequestService` gets it through `RequestResult.Text`. Endpoints answer `ApiProblem.From`.
- Texts of this area (Discover, people, search, surprise, history) live in `Localization/Texts/<lang>/problems.discover.json`, which owns the defaults of `discover.*`, `feature.unavailable`, `person.not_found`, `search.query_invalid`; site keys of other owners' codes are prefixed `discover_`, `surprise_`, `history_`. `SurpriseFilter.Validate` returns a `SurpriseFilterError` (message + text). Search terms are never arguments.
