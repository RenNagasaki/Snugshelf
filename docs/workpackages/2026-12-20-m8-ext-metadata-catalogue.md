# M8 wave 2: addon extension points, metadata and catalogue providers (contract 1.4.0)

Implementation plan: [2026-12-20-m8-ext-metadata-catalogue](../plans/2026-12-20-m8-ext-metadata-catalogue.md)

## Goal

Metadata providers and catalogue providers become extension points of the addon contract (contract 1.4.0, ADDONS.md
1.1, 2.1, 3, 9.2), so a third-party addon can match and refresh items of its kinds and serve Discover titles without
server changes. TMDB and NFO become built-in implementations of the same contract, reached through the same host
adapter as addon providers, and every TMDB use of the core goes through the contract, so the later first-party addon
plan `snugshelf.tmdb`/`snugshelf.nfo` only moves code into packages. Second of four serial extension point plans
(D168 (1)).

Decisions (session of 2026-12-20, decisions 1 to 12 with the developer, 13 to 16 from the plan review; recorded as
D169 unless a parallel plan took that number first):

1. **Two extension points, one id space.** A metadata provider matches and refreshes items of the kinds it declares
   (fields, images, people with photos, collections, the raw age rating, external ids, series status, original
   language per D162, seasons and episodes per episode ordering, candidate search for fix-match). A catalogue provider
   serves titles outside the libraries (catalogue lists including the AniList current season list, title and title
   details with trailers and gallery, alternate ids, person bio and person titles, similar titles, aired episodes for
   the air check, an exact title search, key validation, provider images). Provider ids are short and unprefixed
   (`^[a-z0-9][a-z0-9.-]{0,31}$`, the `CatalogueId` provider rule), like library type names (D168 (4)): an id already
   registered (built-in, or by an earlier addon in id order) refuses the later addon; the metadata provider and the
   catalogue provider of one addon may share an id and then share the identity (`ExternalId.Provider` = catalogue
   provider id = `Person.ProviderId` = `Collection.ProviderId`, D166 (4)). **Identity keys:** each metadata provider
   declares the external id keys it treats as identifying (`IdentityKeys`; built-in `tmdb`: `tmdb`, `imdb`, `tvdb`;
   `nfo`: none, its ids count as safe ids as today) and validates manual ids of its keys (`IsValidId`, default 1 to 200
   characters of `[A-Za-z0-9._~:-]`). `file` is reserved; an addon provider id equal to an identity key of an earlier
   provider (built-in `imdb`, `tvdb`) is accepted only when the addon declares that key as its own identity key.
2. **Built-ins on the contract.** `Snugshelf.Metadata` references `Snugshelf.Addons.Abstractions`; built-in metadata
   providers `nfo` and `tmdb` and the built-in catalogue provider `tmdb` implement the contract interfaces; one host
   adapter per extension point turns every contract provider, built-in or addon, into the core view. Built-ins come
   first (`nfo`, `tmdb`), then addon providers by addon id and registration order. Names, codes, job kinds
   (`anime-mapping`, `episode-air-check`) and stored values stay (the added-at provider stays `snugshelf.nfo`); the
   first-party addon plan renames. **Failures:** a provider signals a temporary outage with the contract's
   `ProviderUnavailableException` (refresh: that provider failed for the item, stored ids and values kept; request
   paths: 503 `metadata.provider_unavailable`, image routes keep 502); any other exception and an exceeded time limit are handled the same
   way and raise `addon.handler_failed` for addon providers only. Addon calls run in `AddonFailureGuard` with 10 s per
   refresh call, 5 s per request call and 15 s per catalogue list page; built-in providers run without the guard's
   limit (their HTTP timeouts apply) and never raise `addon.handler_failed`.
3. **The NFO provider** reads NFO files and local artwork files (Kodi convention); without it in a library's list
   there are no local images. Local theme files stay core (D162).
4. **Ordered provider list per library.** Library setting `MetadataProviders` (array of provider ids, absent = the
   library type's default); the contract's library type gains a default list (additive member, empty by default);
   movies and shows default to `["nfo", "tmdb"]`, clips and youtube to `[]`; at the freeze, default ids that are not
   registered or serve no kind of the type are dropped from the effective default with a log warning. The refresh asks
   the providers in list order that are registered, active and serve the item's kind; each provider gets the external
   ids the earlier ones (and path tags) produced; an earlier provider wins, a later one fills only empty fields and
   empty lists, images are candidates in list order (first loadable per kind wins), external ids are added only for new
   keys; locked fields stay. Writing the setting checks known ids (registered at this start), no duplicates and that
   each serves a kind of the type (400 `library.settings_invalid`); a stored id of a provider that is missing later
   stays and is skipped. The write checks of this decision and of decision 8 refuse only new or changed values
   (precedent: rating country, D66 (11)): an unchanged stored list or ordering is accepted on `PUT /libraries/{id}`
   and `PATCH /items/{id}` even when its provider is missing or inactive. The list is editable through `/api/v1` and a sortable list in the WebUI library dialog.
   **Core setting keys** (`MetadataProviders`, `EpisodeOrdering`, `FileNumbering`, `Language`) are canonicalized to
   PascalCase for every library type (addon keys stay as sent), and their impact is a core impact applied in addition
   to the type's own (amends D48 "decided only by the type handler"): a changed `MetadataProviders` enqueues a library
   refresh, a changed `EpisodeOrdering` refresh then rematch. **Unmatched** (`listUnmatched`, admin content) = no
   external id of an identity key of a registered provider in the library's effective list.
5. **Not active = absent.** A provider counts only while its addon is available (`IAddonAvailability`, per call) and
   it reports itself active (contract member; the built-in TMDB providers are inactive without a TMDB key). Without an
   active catalogue provider the 9.2 row applies: Discover, the Stoebern tab (route `library/{id}/browse`), requests
   of Discover titles, recommendations of Discover titles, person titles and similar titles are off, their views and
   navigation entries are absent, their operations answer 409 `feature.unavailable`; stored wishes, requests and
   recommendations stay listed; `getItemExtras` answers 200 with empty trailers and gallery; `getPerson` answers
   without the bio fields and without a provider call; approve and retry of stored requests keep working from the
   stored request data, and the request sync skips its title lookups; the air check only moves its date. A catalogue
   id of a provider that is not active answers like an unknown title (404 `discover.not_found`); "no active catalogue
   provider at all" (409) is checked before "provider of this id not active" (404). Recommending a library item needs
   no active provider (its catalogue id comes from decision 10). Until request backends (1.5.0) only `tmdb` titles can
   be requested: `createRequest` for a title of another provider answers 409 `media_request.no_target`, and views and
   the WebUI leave the request action out for such titles through an additive `requestable` field on Discover titles,
   set by the same helper `createRequest` uses. 503
   `metadata.provider_unavailable` stays for failures of an active provider. Without any active metadata provider for
   a library, items keep their metadata, the refresh succeeds with result counter `noProvider`, fix-match candidates
   and match answer 409 `metadata.no_provider` (for video libraries `nfo` is always active, so this needs an emptied
   list or an addon type). The change from 503 to 409 for an unconfigured TMDB is a behaviour change for clients
   (D169, TESTPLAN mixed states); clients treat both as "feature off".
6. **Catalogue lists.** A provider describes its lists as `CatalogueList(Key, LabelKey, ContentKind, Places,
   GroupKey?, LibraryFilter?)`: key `^[a-z0-9][a-z0-9.-]{0,63}$`, content kind `movie`/`series`, places `discover`
   and/or `library`, an optional group label key for the "<group>: <list>" title prefix, and an optional neutral
   library condition (a library setting key and the boolean it must have, evaluated by the host, an absent key counts
   as false; tmdb's anime lists require `Anime` = true, its other library lists `Anime` = false). The condition filters
   only the Stoebern tab; `discover` shows every `discover` list (developer decision 2026-12-21). The tmdb keys are
   `<category>.<list>.<kind>` in lower case with hyphens (`movies.trending.movie`, `shows.on-the-air.series`,
   `anime.current-season.series`, ...); one mapping table from today's triple (`category`, `list` as the camelCase
   `DiscoverList` value, `kind` `movie`/`show`) to the key lives in the tmdb provider, and `listDiscoverLists` returns
   the legacy triple next to each tmdb list, so the WebUI maps old URLs without its own table. A new operation
   `listDiscoverLists` lists the lists of every active catalogue provider (provider id, key, localized label and group
   label, content kind, places, library condition). `GET /discover?category=&list=&kind=` keeps its answers and maps to
   provider `tmdb`; `GET /discover?provider=&list=` takes a list key (`category` and `kind` are ignored then). Lists
   are grouped per provider (built-in `tmdb` first, then addons by id); with one active provider documents and pages
   look as today (no provider headings), with more each group carries the provider's label; Discover documents carry
   `addons-changed` in `staleOn` when an addon list is in them (D168 (d) pattern). The Stoebern tab exists for every
   library with at least one `library` list of an active catalogue provider that is in the library's effective metadata
   provider list and passes its library condition; the content kind filters only when the library type has one
   (developer decision 2026-12-21; amends VIEWS.md 8.2 "only for movie and show libraries"). The WebUI uses `/discover?provider=&list=`; old
   `category/list/kind` URLs keep working. Titles are never merged across providers. No user-facing catalogue search
   in this plan.
7. **Fix-match per provider.** Every searching metadata provider in the library's effective list can be chosen,
   default the first; `listMatchCandidates` gains an optional `provider`, candidates keep their `provider` field;
   `matchItem` accepts a registered provider id of the effective list or one of its identity keys (built-in `tmdb`:
   `tmdb`, `imdb`, `tvdb`, as today) and answers 400 `item.match_invalid` when `IsValidId` refuses the value. The
   WebUI offers a choice when there is more than one. `Item.MatchKey` (D119) is the term of the first searching
   provider of the effective list that produced the item's identity; a re-match asks only that provider.
8. **Episode orderings come from providers** (D48): a provider reports its orderings with local names
   `^[a-z0-9][a-z0-9-]{0,31}$`, stored as `<providerId>.<name>` (`tmdb.aired` unchanged; `ProviderOf` splits at the
   last dot); `file` stays core; the provider of the chosen ordering assigns seasons and episodes. The effective
   ordering without a stored value is the first ordering of the first registered provider in the effective list that
   reports one, else `file` (independent of `IsActive`, so a missing TMDB key changes nothing); one Core helper
   computes it for the refresh and for Import. An effective ordering of a provider that is not active keeps the stored
   numbering like a provider failure today. Writing a value that is
   neither `file` nor an ordering of an active provider in the effective list answers 400 `item.ordering_unavailable`;
   the per-series check (`PATCH /items/{id}`) gets the library through `ISettingsValidator`.
9. **Provider images** through a new signed route `GET /api/v1/images/provider/{providerId}/{key}`
   (`getProviderImage`): key 1 to 200 characters of `[A-Za-z0-9._~-]`, one path segment (the tmdb provider maps its
   image path `/abc.jpg` to key `abc.jpg`); query `size` from the provider's declared size list (tmdb `w185`, `w300`,
   `w780`, `w1280`; default the first); signed with reference `provider-image:<providerId>:<size>:<key>`; the host
   asks the provider for the bytes and answers them only when the sniffed type is `image/jpeg`, `image/png` or
   `image/webp` (else 502), at most 10 MiB, `Cache-Control: private, max-age=600`, `X-Content-Type-Options: nosniff`,
   an `ETag` over provider id, key, size and bytes, 304 on `If-None-Match`; 502 `metadata.provider_unavailable` on a
   provider failure. TMDB URLs keep the form `/images/tmdb/{name}` (`getCandidatePoster`, answers unchanged), so no
   client changes. Remote image URLs from providers are fetched only through `SafeDownloader`; local image paths are
   resolved (`ResolveLinkTarget`) and must lie below the item's library folders.
10. **The item's catalogue id** (D166 (6)) is built from the item's external id of the first registered catalogue
    provider (built-in order, then addon id) the item has an id of, independent of `IsActive`, by one helper of the
    catalogue registry; similar titles, trailers, extras, recommendations of library items and admin content use it;
    whether a Discover operation on it answers is decided by decision 5.
11. **Air check across providers:** the catalogue provider of a watched show's or wish's catalogue id reports aired
    episodes; `tmdb` keeps its dedupe key `aired:{key}:{s}x{e}` and payload `tmdbId` (D166 (7)); other providers use
    `aired:{provider}:{key}:{s}x{e}` and payload `catalogueId`. Job kind, schedule and the result counters stay.
12. **`TransitionalCatalogue` shrinks:** `CheckTitle` and `IsTmdbKey` move into the catalogue registry and the
    built-in TMDB provider; the provider id of Discover, people, collections, recommendations and the item catalogue id
    come from the registries; `TmdbProviderId`, `TvdbProviderId`, `IsTmdb` and `Tmdb(key)` remain only for the *arr,
    Plex and watchlist import code until the 1.5.0 and 1.6.0 plans. The architecture test forbids `TransitionalCatalogue`
    and the literal `"tmdb"` in `Snugshelf.Metadata` outside `Providers/Tmdb/**`, `Providers/Nfo/**` (NFO `uniqueid`
    types) and `Anime/**` (the AniList mapping belongs to the TMDB catalogue until the first-party plan), and in
    `Snugshelf.Server` outside the `images/tmdb` alias; the type `ITmdbClientProvider` is referenced only in
    `Providers/Tmdb/**` and `Anime/**`. The About view lists the attribution texts of active providers (optional
    contract member `AttributionLabelKey`, set by the built-in tmdb), so the server never looks up `tmdb` by id. The
    *arr holdings lookup in `Discover/` becomes a generic (provider, key) lookup against `ExternalHoldingCatalogueId`.
    `CatalogueErrors.FeatureUnavailable` (`feature.unavailable`) joins Core for Metadata and Integrations, equal to
    `AddonErrors.FeatureUnavailable` (test).
13. **Person photos and posters without a migration:** stored values keep today's form per provider: tmdb rows
    (`Person.ProfilePath`, `WatchlistWish.PosterPath`, `MediaRequest.PosterPath`) keep `/abc.jpg`, the tmdb photo
    cache path stays `people/<sha256(stored path)[..16]>` (existing files keep working), and only the provider image
    route and the contract use the slashless key. Rows of other providers store the provider image key; their photo
    cache path hashes `<providerId>:<key>`. A person's photo belongs to the provider in `Person.ProviderId`; credits
    without a person key carry no provider photo; keys longer than `Person.MaxProfilePathLength` are dropped. Wish and
    request posters are signed with the row's `CatalogueProvider` (`IDiscoverPosterUrls` takes (provider, key) pairs).
14. **Network before the transaction (R-H1, B1-b) for providers:** provider calls run only in the prefetch and are
    memoized under `RemoteCalls.CacheKey("provider", providerId, operation, kind, own key, sorted known ids, title,
    year, language, ordering, season)`; the live fallback (`AllowLive`) never calls a provider: a missing provider
    result in the transaction counts as that provider's failure for this item. Library settings reach providers as a
    deep clone.
15. **Collections are metadata:** provider collections are written by metadata providers and stay as stored rows when
    their provider is gone; ADDONS.md 9.2 drops "TMDB collections" from the catalogue row.
16. **Core holds only what Core and Data need** (registries, `IsActive`, `ServesTitle`, the item catalogue id helper,
    identity keys, orderings, the default ordering); `Snugshelf.Metadata` uses the contract records directly, no
    second record set.
17. **File-reading providers are contract members (developer decision 2026-12-21, after the audit).** The three members
    the built-in `nfo` used outside the contract move into `IMetadataProvider` (still 1.4.0, not yet released), so the
    later `snugshelf.nfo` plan only moves code: `ReadsFiles` (default false; such a provider is asked for seasons and
    episodes too, runs in both refresh passes outside the network memo, and its ids count as safe ids that replace
    stored ones, D67), `KeyOwner` (default null = the provider's own id; the provider whose person, collection, photo
    and external id keys the results carry) and `GetSeasonFromFilesAsync(query, seasonNumber)` (default null; asked
    only of providers with `ReadsFiles`). Both static members are read once at load. A `KeyOwner` that names no
    provider id registered at this start (built-in, the addon itself, or another addon) refuses that addon provider at
    the end of the addon load, before the freeze, naming id and owner (the addon stays loaded). Addon file-reading providers run in the guard with the time limit of their call
    kind (season from files: 10 s like a season). `IBuiltInMetadataProvider` keeps only `Id`.

## Starting point

`main` at 420009b9 (CI on the shared mirror template). Contract 1.3.0 (`ContractInfo.Version`, D168). Inventory of
2026-12-20:

- One TMDB entry point `ITmdbClientProvider` (`Metadata/Refresh/MetadataRefresher.cs`, implementation in
  `MetadataRefreshJob.cs`, `null` without `Metadata:TmdbApiKey`); `TmdbClient` partials for metadata, Discover, details,
  person credits and recommendations; `LocalFiles` + `NfoReader` as one local source read before TMDB
  (`MetadataRecord.FillFrom`, earlier source wins); identity providers `tmdb`, `imdb`, `tvdb` hard-coded in the
  refresher, in `listUnmatched` and in `ItemService` id validation.
- TMDB consumers outside the refresh: `Discover/**` (lists as enums `DiscoverCategory` x `DiscoverList`, titles,
  details cache, people upsert, poster URLs), `Anime/**` (AniList season list, Fribb mapping job), `Similar/**`,
  `People/PersonService` (bio, titles), `Images/CandidatePosters` + `TmdbImageCache` (route `/images/tmdb/{name}`,
  `size` names, no ETag), `Images/PersonPhotoFiles`, `Items/ItemService` (fix-match, `CatalogueIdOf`),
  `Items/ItemExtras`, `Items/AdminContentService`, `Notifications/EpisodeAirCheckJob`,
  `Server/Views/Engine/ViewFeatures` (`CatalogueProvider = TMDB client present`), `Server/Api/RecommendationReader`,
  `Data/Social/RecommendationService`, `Integrations/Requests/RequestTitleIds` (`IsTmdb`).
- Without a key Discover, person titles, similar and fix-match answer 503 `metadata.provider_unavailable`; no Discover
  operation answers `feature.unavailable` yet (ADDONS.md 9.2 row). CI E2E runs without a TMDB key.
- Episode orderings: `Core/Libraries/EpisodeOrderingRules` (`tmdb.aired` default, `file`, `ProviderOf` at the first
  dot; read by Metadata and Import), validated in `Metadata/MetadataSettings.cs`, hard-coded in
  `web/src/ui/libraries.ts`. Library settings of addon types are stored with keys as sent (D168 (b)). Fix-match
  providers hard-coded in `web/src/metadata/FixMatchDialog.tsx`; Discover lists hard-coded in
  `web/src/discover/discover.ts`.
- Host precedent: theme sources (`Server/Addons/Registries/AddonThemeSources.cs`, `AddonFailureGuard`,
  `IAddonAvailability`), library types (`ContractLibraryTypes`, `BuiltInContributionNames`, freeze after step 8a).
- 31 IntegrationTests files use `FakeWeb`/`FakeProviders`; golden view fixtures in `IntegrationTests/Views/Golden`
  cover no catalogue provider (the browse fixture is a redirect).

## Scope

1. **Contract 1.4.0** (additive; `ContractInfo.Version` and assembly version 1.4.0): namespace `Metadata`
   (`IMetadataProvider`, query, result, season and episode records, image references (local path, provider image key
   or http(s) URL), credits with person key and photo key, collection, raw age rating, orderings, search candidates,
   `IdentityKeys`, `IsValidId`, `IsActive`); namespace `Catalogue` (`ICatalogueProvider`, `CatalogueList`, list page,
   title, title details with trailers and gallery, person bio and titles, similar titles, aired episodes, exact title
   search, key validation, `IsActive`); `IProviderImages` (sizes, bytes for a key and size) shared by both;
   `ProviderUnavailableException`; builder `AddMetadataProvider<T>(id)` and `AddCatalogueProvider<T>(id)`;
   `ILibraryType.DefaultMetadataProviders` (default member, empty); manifest keys `metadataProviders` and
   `catalogueProviders`; translations for provider, list and group labels (`metadataProviders.<id>`,
   `catalogueLists.<id>.<key>`, `catalogueGroups.<id>.<key>`).
2. **Loader and registries:** validation of ids, collisions and reserved ids (decision 1), a provider id in
   `contributes`, labels in `en`; core-side registries of metadata and catalogue providers frozen with the library
   types after step 8a, fed by one adapter per extension point (built-ins first); failure and time limits of decision
   2; one availability snapshot per request or refresh item; shared helpers both sides need (provider image URLs,
   person photo files per provider, the item catalogue id, the default ordering, core setting key canonicalization).
3. **Metadata side:** built-in `nfo` and `tmdb` metadata providers; the refresh, reactivation, versions, rematch,
   person photos, collections, age ratings and episode orderings through the registry (decisions 3, 4, 8, 13, 14);
   fix-match per provider and the unmatched rule (decisions 4, 7); the provider image route with the `tmdb` alias
   (decision 9); library setting `MetadataProviders`, `listMetadataProviders` (id, localized label, kinds, search,
   orderings, image sizes, active) and `defaultMetadataProviders` on `listLibraryTypes`; the 9.2 row "metadata without
   any provider".
4. **Catalogue side:** built-in `tmdb` catalogue provider (catalogue lists, AniList current season with the mapping
   job, details, trailers, people, similar, aired episodes); Discover, people, similar, extras, admin content,
   recommendations, request title lookups and the air check through the registry (decisions 5, 6, 10, 11);
   `listDiscoverLists`; the 9.2 row of Discover with 409 `feature.unavailable`; `TransitionalCatalogue` shrunk
   (decision 12).
5. **Server views:** catalogue availability from the registry (root entry, Discover routes, Stoebern tab, person
   titles, similar section, trailers, the About TMDB attribution follows the tmdb provider's `IsActive`); Discover
   documents grouped per provider (decision 6); golden fixtures (existing ones and the Discover and Stoebern ones
   recorded before wave 2) unchanged for the built-in-only setup.
6. **WebUI:** sortable provider list in the library dialog, orderings from `listMetadataProviders`, fix-match
   provider choice, Discover and the Stoebern tab drawn from `listDiscoverLists` with provider groups, 409
   `feature.unavailable` handled like an absent feature; texts de/en; E2E specs keep Discover coverage through
   `page.route` stubs; design sync.
7. **Fixture addons:** `Fixtures.Library` (`org.example.books`) gains metadata provider and catalogue provider
   `bookdb` (kinds `book-series`, `book-volume`, `book`, `booklet`; a searching provider with an ordering; a catalogue
   list, title details, a person with titles, an image); `Fixtures.Full` gains metadata provider `fullmeta` for
   `movie` that fills only empty fields after `nfo` and `tmdb`, with switchable failure modes (throws, outage, exceeds
   the time limit, inactive).
8. **Docs:** ADDONS.md, VIEWS.md, REQUESTS.md, DATA_MODEL, ARCHITECTURE, D169 (amends D48 and VIEWS.md 8.2),
   TESTPLAN (by-hand check and mixed states), the CLAUDE.md files of the touched units.

## Out of scope

- Request backends and media managers (1.5.0), import and feed sources and user-scoped secrets (1.6.0); the *arr,
  Plex and watchlist import uses of `TransitionalCatalogue` (Import changes only to call the shared default ordering).
- Moving code into first-party packages, renaming built-in names, codes, job kinds or stored values, TMDB server
  settings and air check state into the addon store, the first-party 9.2 host tests with a disabled `snugshelf.tmdb`
  or `snugshelf.nfo`: first-party addon plans.
- A user-facing catalogue search, merging titles across providers.
- Addon installation and updates, addon settings forms, server-localized problem details for core codes.
- Backlog items (failed-request duplicates, PostgresFixture, no TVDB id, 4K versions, hide YouTube subscriptions).

## Acceptance criteria

- [x] `ContractInfo.Version` and the assembly version are 1.4.0; `BaselineTests` and the architecture tests are green;
      the abstractions assembly gained no package reference; `Snugshelf.Metadata` references it (layering rule
      updated); a 1.3 library type without `DefaultMetadataProviders` still binds.
- [x] The built-in `nfo` and `tmdb` metadata providers and the `tmdb` catalogue provider are contract implementations
      reached through the same adapters as addon providers; `ITmdbClientProvider` is used only inside
      `src/Snugshelf.Metadata/Providers/Tmdb/` and `Anime/`; the architecture test of decision 12 passes with a negative
      control; every existing test suite is green, except expectations listed in D169 as changed on purpose (503 ->
      409 without a TMDB key); the golden view fixtures, including the Discover and Stoebern fixtures recorded before
      wave 2, are unchanged.
- [x] Each refuses exactly the later addon and the server starts (tests): provider id of a built-in or an earlier
      addon, invalid id, `file`, an identity key of an earlier provider not declared as own, provider missing from
      `contributes`, provider without an `en` label, list without an `en` label, invalid list key, ordering name with a
      dot, metadata provider for a kind no registered type provides; one addon with the same id for both points loads.
- [x] With `Fixtures.Library`: a `books` library (default list `["bookdb"]`, no stored ordering) scanned and refreshed
      carries the `bookdb` title, summary, external id, image, person with photo and collection on its items and
      `bookdb.volume` numbering on its entries; its items are not in `listUnmatched`; fix-match lists `bookdb`
      candidates whose provider image URLs answer through the provider image route; `listDiscoverLists` names the
      `bookdb` list in de and en; `GET /discover?provider=bookdb&list=new-books` answers titles with `catalogueId`
      `bookdb:<key>`; title details, a wish, person titles, the Stoebern tab of the `books` library and the Discover
      view grouped per provider resolve for a primitive-only catalogue (host tests).
- [x] With `Fixtures.Full`: a movie refreshed with list `["nfo", "tmdb", "fullmeta"]` keeps NFO and TMDB values and
      gets only the fields both left empty from `fullmeta`; with list `["fullmeta", "tmdb"]` the `fullmeta` title wins;
      a throwing or late `fullmeta` leaves the item's fields from the other providers, the refresh succeeds and
      `addon.handler_failed` names the addon once for two refreshed items; an outage keeps the stored `fullmeta` id
      without a notice; no `fullmeta` call happens while the refresh transaction is open (tests on SQLite and
      Postgres).
- [x] 9.2 rows (host tests): with `Fixtures.Library` disabled a `books` library refresh succeeds with `noProvider` 1 and
      unchanged items, candidates and match answer 409 `metadata.no_provider`, `bookdb` lists are absent and
      `bookdb:<key>` answers 404 `discover.not_found`; without a TMDB key and without addon catalogue providers the
      root view has no Discover entry, the Stoebern tab redirects, `discover`, `discoverTitle`, `discoverTitleDetails`,
      `addWish`, `getPersonTitles`, `getSimilarItems`, `createRequest` and `sendRecommendation` of a Discover title
      answer 409 `feature.unavailable`, `getItemExtras` answers empty trailers and gallery, `getPerson` answers without
      bio, approve and retry of a stored request still answer as before, stored wishes, requests and recommendations
      are still listed, the air check moves only its date, a library item can still be recommended and keeps its
      `catalogueId` `tmdb:<id>`, and a shows library without a stored ordering keeps `tmdb.aired`; a TMDB failure with a
      key still answers 503; with the fake TMDB key `createRequest` for `bookdb:<key>` answers 409
      `media_request.no_target` and its Discover view has no request action.
- [x] Library settings: `MetadataProviders` with an unknown id, a duplicate or a provider without a kind of the type
      answers 400 `library.settings_invalid`; a change enqueues one library refresh, an `EpisodeOrdering` change a
      refresh then rematch, also for a `books` library sent in camelCase; renaming a library whose stored list names
      an unregistered provider answers 200 and keeps the list; `ProviderOf("my.prov.aired")` is `my.prov`;
      `listLibraryTypes` shows `defaultMetadataProviders` (`["nfo","tmdb"]` for movies and shows);
      `listMetadataProviders` answers labels in de and en (tests).
- [x] Provider image route: a `bookdb` image answers with ETag and 304, an unsigned request 401, an unknown provider
      404, a failing provider 502, an SVG answer of the provider 502, and `/images/tmdb/{name}` answers as before;
      the same photo key from two providers gives two cache files; an existing tmdb person photo file is reused without
      a download; a `bookdb` wish lists a `posterUrl` under `/images/provider/bookdb/` (tests).
- [x] Air check: a watched `bookdb` wish with an aired episode notifies with dedupe key `aired:bookdb:<key>:1x1` and
      payload `catalogueId`; a `tmdb` show keeps `aired:{key}:{s}x{e}` and `tmdbId` (tests).
- [x] `docs/api/openapi.json` exported; `npm run api:check` green; `CI_COMMIT_BEFORE_SHA=420009b9 node
      tools/ci/openapi-breaking.mjs parent` reports no breaking change (expected: none; every changed operation
      declares its new 409).
- [x] WebUI: library dialog with the sortable provider list and provider orderings, fix-match provider choice, Discover
      and the Stoebern tab drawn from `listDiscoverLists` with provider groups, 409 `feature.unavailable` drawn as the
      absent feature; no hard-coded TMDB list, ordering or match provider left in `web/src` (unit test scan with a
      negative control); lint, typecheck, unit tests green; the Playwright projects of `admin.spec.ts`,
      `discover-detail.spec.ts`, `a11y.spec.ts`, `sidebar.spec.ts`, `social.spec.ts`, `library-tabs.spec.ts` and
      `browse.spec.ts` green in a local run (Discover through `page.route` stubs, plus one assertion that without a
      provider the sidebar has no `discover` entry and the Stoebern tab redirects); design synced.
- [x] Decision 17: `ReadsFiles`, `KeyOwner`, `GetSeasonFromFilesAsync` are `IMetadataProvider` members with documented
      defaults (`ProviderContractTests`); the built-in `nfo` uses only contract members; an addon file-reading provider
      in `Fixtures.Full` fills a season and an episode from a sidecar file, its ids replace stored ones, a throwing call
      is that provider's failure; an unknown `KeyOwner` refuses the provider before the freeze (host tests, both providers).
- [x] Docs of scope 8 updated, D169 recorded, CLAUDE.md files within budget.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green on the plan branch; the touched IntegrationTests namespaces
      green on SQLite and on Postgres (`SNUGSHELF_TEST_PG` on the Docker host).

## Post-merge checks

- The origin/main pipeline after the developer's push is green (qualified CI, including `e2e` and `openapi:breaking`).

## Open questions

None.
