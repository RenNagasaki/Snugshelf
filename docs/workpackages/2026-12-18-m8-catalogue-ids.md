# M8 wave 2: catalogue ids

Implementation plan: [2026-12-18-m8-catalogue-ids](../plans/2026-12-18-m8-catalogue-ids.md)

## Goal

Titles that are not (yet) items are identified by a provider-neutral **catalogue id** (provider id plus key, API form
`tmdb:12345`) instead of a TMDB id, so the later catalogue provider extension point (contract 1.3.0) and the
`snugshelf.tmdb` addon can own TMDB without the core naming it (ADDONS.md 2.2 and 6.3, D159). People, collections, the
`AddedAt` source, the series status and the match key become provider-neutral in storage and API at the same time.
Second plan of the serial M8 wave 2 series (roadmap split of 2026-12-18: catalogue ids first, then neutral core
tables, because `ExternalHolding` and `MediaRequest` of the next plan carry catalogue ids).

Decisions of 2026-12-18 (session file; recorded as D166 by this plan):

1. **Storage:** two columns per catalogue id (provider id, key), the form ADDONS.md 6.3 gives the target
   `Person.ProviderId`/`ProviderKey`; further ids of the same title (today only `tvdb` on requests) as a JSON map
   provider id -> key. **API:** one string `catalogueId` = `<provider>:<key>`.
2. **Title identity** = (kind, catalogue id): `DiscoverKind` (`movie`, `show`) stays next to the catalogue id in
   storage, routes and DTOs, because TMDB ids are unique only per kind.
3. **`CollectionKind` and `AddedAtSource` are neutral in the API too** (breaking like `catalogueId`): collection kind
   `provider` with a `provider` field; added-at source `provider` with `addedAtProvider`.
4. **Provider ids:** the catalogue provider id is the stable short id `tmdb` (the ADDONS.md form `tmdb:12345`; it
   equals `ExternalId.Provider` of the same provider, which every title-to-item join relies on). Added-at providers
   are stored as the addon ids the first-party addons will carry (`snugshelf.arr`, `snugshelf.nfo`), so their plans
   change no stored value. Until the tmdb addon exists, `tmdb` is one transitional constant in `Snugshelf.Core`
   (Data, Integrations, Import and Cleanup do not reference Metadata). Core and Data spell it nowhere else, and every
   catalogue-to-item join uses the constant; modules with TMDB-specific code (TMDB client, NFO, Discover lists, *arr,
   Plex) keep their own literals until their addon plans. The two added-at provider ids are transitional constants
   next to `AddedAtRules` in `Snugshelf.Core/Items`.
5. **Items carry a server-built `catalogueId`** (from the item's external id of the catalogue provider, `null`
   without one), so no client builds `tmdb:` itself (API-first).
6. **Untouched here:** `ArrLibraryEntry` and the lock key `arr-request:{kind}:{tmdbId}`; the plan "Neutral core
   tables" replaces them with `ExternalHolding` and `request-send:{serviceId}:{catalogueId}`.
7. **Kept as they are:** the aired notification dedupe key `aired:{key}:{s}x{e}` and its payload key `tmdbId` (both
   built and read only by the TMDB air check job, which moves into the tmdb addon); no redirect of old WebUI URLs
   `/discover/{kind}/{number}` (the client would have to know that a bare number means `tmdb`).

## Starting point

`main` at 47d3c0da (neutral item kinds, D165). TMDB ids as title identity (inventory of 2026-12-18; reproducible with
`git grep -lE 'TmdbId|TvdbId|tmdbId|tvdbId|DiscoverSeenAt|CollectionKind|AddedAtSource|MatchQuery|IsTmdbId'` over
`src`, `tests`, `web/src`, `web/e2e`, docs; migrations excluded):

| Entity | Columns today | Indexes and defaults today |
|---|---|---|
| `MediaRequest` | `Kind`, `TmdbId` (required), `TvdbId` (shows, Sonarr adds by it) | (Kind, TmdbId) |
| `WatchlistWish` | `Kind`, `TmdbId` | unique (UserId, Kind, TmdbId); (Kind, TmdbId) |
| `Recommendation` | `Kind`, `TmdbId` | unique filtered `IX_Recommendation_OpenPerTitle` (FromUserId, ToUserId, Kind, TmdbId) where `DismissedAt` is null |
| `UserNotification` | `TargetKind`, `TargetTmdbId` | (TargetKind, TargetTmdbId) |
| `Person` | `TmdbId`, `DiscoverSeenAt` | unique TmdbId; NameKey |
| `Collection` | `Kind` (`Tmdb` for TMDB and NFO sets, `Manual`, `Smart`), `TmdbId` (null for NFO sets) | unique TmdbId filtered `"Kind" = 'Tmdb'`; NameKey; DB default `'Tmdb'` (`AddFeedbackI`) |
| `Item` | `AddedAtSource` (`Import`, `Arr`, `Nfo`, `MTime`, `Scan`), `SeriesStatus` (`Continuing`, `Ended`), `MatchQuery` (`Title\|Year`, D119) | none |

- API: routes `GET /discover/{kind}/{tmdbId}`, `GET /discover/{kind}/{tmdbId}/details`,
  `DELETE /discover/watchlist/{kind}/{tmdbId}`; query `tmdbId` of `listRecommendationRecipients`; sort value
  `tmdbId` of `listAdminContent`; `tmdbId` in the schemas `AdminContentRow`, `DiscoverDetailsView`, `DiscoverEntry`,
  `DiscoverTitleView`, `NotificationTargetView`, `RecommendationInput`, `RecommendationView`, `RequestCreate`,
  `RequestView`, `WishRequest`; enums `CollectionKind` (`tmdb`, `manual`, `smart`, `CollectionService.cs:24,42`) and
  `AddedAtSource` (`ItemService.cs:56`). No serialized DTO carries `tvdbId`. The image pass-through
  `/images/tmdb/{name}` (`TmdbImageKind`) is not a title identity and stays.
- View routes: `discover/{kind}/{catalogueId}` already has the name but parses a TMDB id
  (`DiscoverRouteValues.Parse` -> `DiscoverService.IsTmdbId`); `discover/{kind}/{tmdbId}/request`. VIEWS.md 196,
  599, 600 and the 8.4 example (830-838, copied verbatim into `views-8.4-examples.json` and `ViewExamples.cs`).
- `DiscoverService.IsTmdbId` serves two purposes: Discover title ids and raw item external ids (`ItemExtras.cs:45`,
  `SimilarItemsService.cs:52`).
- WebUI: router path `/discover/$kind/$tmdbId`; links from notifications and recommendations; the slot title
  `{ kind, tmdbId, itemId, name }` built from `item.externalIds.tmdb` (`web/src/item/slots.ts:43`); collections
  compare `kind !== 'tmdb'`.
- Other JSON: user export keys `tmdbId` (parts `requests`, `RequestDataServices.cs:60`, and social) and
  `targetTmdbId` (`SocialExportParts`); the export copies notification payloads raw.
- Event `RequestBecameAvailable(RequestId, UserId, Kind, TmdbId, Is4K)`.
- Invalid ids answer 400 `discover.id_invalid` (already neutral), also for body fields (`DiscoverService.cs:262`).
- OpenAPI: a value type with a type-level converter needs a schema transformer (`SnugshelfHost.cs:293-316`, done for
  `ItemKind`).
- SQLite: an EF rebuild of `Item` drops the search triggers `Item_Search_*` (`src/Snugshelf.Data/CLAUDE.md`).
- Delta sync clients find changed items by `Item.UpdatedAt` (D157).

## Scope

1. **Value type** `CatalogueId` in `Snugshelf.Core/Catalogue` (provider id, key; `TryParse`/`Parse`/`ToString` in the
   form `<provider>:<key>`, split at the first `:`; provider 1 to 32 characters `[a-z0-9][a-z0-9.-]*`; key 1 to 200
   characters of `[A-Za-z0-9._~:-]`, so every id is a valid path segment and view route segment). JSON as one
   string; an OpenAPI schema transformer documents it as `type: string` with that pattern and example `tmdb:603`.
   Transitional constant `TransitionalCatalogue.TmdbProviderId = "tmdb"` next to it, documented as removed by the tmdb
   addon plan.
2. **Schema** (migration `CatalogueIds`, both providers, data carried over):
   - `MediaRequest`, `WatchlistWish`, `Recommendation`: `TmdbId` -> `CatalogueProvider` + `CatalogueKey` (`tmdb`,
     old value); `MediaRequest.TvdbId` -> `AlternateIds` JSON text `{"tvdb":"<id>"}` (`null` when none). Indexes over
     (Kind, CatalogueProvider, CatalogueKey) with the same uniqueness and filters.
   - `UserNotification`: `TargetTmdbId` -> `TargetCatalogueProvider` + `TargetCatalogueKey`, index rebuilt.
   - `Person`: `TmdbId` -> `ProviderId` + `ProviderKey` (unique pair; `tmdb` where `TmdbId` was set),
     `DiscoverSeenAt` -> `CatalogueSeenAt`.
   - `Collection`: kind `Tmdb` -> `Provider`; `TmdbId` -> `ProviderId` + `ProviderKey`, `ProviderId` `tmdb` only where
     `TmdbId` was set, NFO sets keep both `null` and are found by `NameKey` as today; unique pair filtered on kind
     `Provider`; the DB default becomes `'Provider'`.
   - `Item`: `AddedAtSource` `Arr`/`Nfo` -> `Provider` plus new column `AddedAtProvider` (`snugshelf.arr`,
     `snugshelf.nfo`); invariant: `AddedAtProvider` is set exactly when the source is `Provider`. `MatchQuery` ->
     `MatchKey` (same content, D119). `SeriesStatus` keeps name and values; its doc says the metadata provider fills
     it. Changed items get `UpdatedAt` = migration time (D157).
   - `Down` restores the exact old values (except `Item.UpdatedAt`) and refuses (fails, nothing changed) when a row
     carries a catalogue provider other than `tmdb` or an `AddedAtProvider` other than the two ids above.
3. **Code** on the new columns; every title-to-item join uses `ExternalId` with the catalogue provider id as
   `ExternalId.Provider`. `IsTmdbId` splits into a raw TMDB number check for item external ids and a catalogue title
   check (kind plus catalogue id; provider `tmdb` with a positive number key). Event
   `RequestBecameAvailable.CatalogueId`. Every `AddedAt` writer (scan, `Reapply`, import `ExecuteUpdate`, version merge,
   reactivation) sets source and provider together; the D19 ranking is unchanged. Admin content sort `catalogueId`:
   provider id, then key length, then key.
4. **API (breaking):** `catalogueId` replaces `tmdbId` in the three routes, the query parameter, the sort value and
   the ten schemas; input fields are strings parsed by the service (invalid -> 400 `discover.id_invalid`, the code of
   today); a well-formed id of a provider no catalogue serves answers like an unknown title today (404 for reads, the
   operation's not-found answer for writes); only a malformed id or a `tmdb` key that is not a positive number answers 400. Item views carry
   `catalogueId`; collection views `kind: "provider"` and `provider`; item views `addedAtSource: "provider"` and
   `addedAtProvider`. `createCollection` refuses kind `provider` as it refuses `tmdb` today.
5. **View routes** `discover/{kind}/{catalogueId}` and `discover/{kind}/{catalogueId}/request` parse a
   `CatalogueId`; VIEWS.md and both 8.4 example copies follow.
6. **Export:** parts `requests` and social write `catalogueId` and `targetCatalogueId` in the `tmdb:603` form.
7. **WebUI** follows: router path `/discover/$kind/$catalogueId` (both `tmdb:603` and the encoded `tmdb%3A603` load),
   links from notifications and recommendations, slot title from `item.catalogueId`, collections by kind `provider`,
   admin content column; `schema.gen.ts` via `npm run api:generate`; renamed texts in every locale. No new UI
   element.
8. **Docs:** D166, DATA_MODEL, ADDONS.md 2.2 and 6.3 (incl. the `UserNotification` row), REQUESTS, VIEWS.md,
   ARCHITECTURE.md, TESTPLAN section 31 with the mixed states, CLAUDE.md of touched units; split
   `src/Snugshelf.Server/Api/CLAUDE.md` (15.3k, over the ~15k budget).

## Out of scope

- `ArrLibraryEntry`, `IArrClient`, `ArrApi`, the lock key `arr-request:` (plan "Neutral core tables"; the lock keeps
  taking the request's key).
- `ExternalService*`, `ExternalHolding`, `ExternalPendingAction`, the *arr columns of `MediaRequest` (`ArrInstanceId`,
  `ArrEntryId`, `QualityProfileId`, `RootFolderPath`, `Tags`), `Is4K`, `Feed*` tables, `FeedEntryState`,
  `DeleteViaManager`, `managerMonitored` (plan "Neutral core tables").
- Renaming `DiscoverKind` or its values; the image pass-through `/images/tmdb/{name}`.
- The catalogue provider extension point and moving TMDB into `snugshelf.tmdb` (contract and addon plans).
- `ExternalId` (already provider plus value), import tables (`ImportSourceItem` keys are opaque, D90, D91).
- Addon extension points, installation and updates, settings forms.

## Acceptance criteria

- [ ] `CatalogueId` parses and formats `tmdb:603`, splits `a:b:c` into provider `a` and key `b:c`, and refuses an
      empty provider, an empty key, an upper-case provider, a provider of 33 characters, a key of 201 characters,
      `tmdb:a/b` and `tmdb:a b` (unit tests in `Core.Tests`); `openapi.json` documents `CatalogueId` as a string with
      the pattern (host test over the document).
- [ ] No property or index named `TmdbId`, `TvdbId`, `TargetTmdbId` or `DiscoverSeenAt` remains on the entities of
      Starting point, no `CollectionKind.Tmdb`, `AddedAtSource.Arr` or `AddedAtSource.Nfo` exists, `ArrLibraryEntry`
      is unchanged (model snapshot diff); no literal `"tmdb"` remains in `src/Snugshelf.Core`
      outside `TransitionalCatalogue` nor in `src/Snugshelf.Data` (source scan in the architecture tests with a
      negative control).
- [ ] Migration `CatalogueIds` exists for both providers, created with `tools/add-migration.sh`;
      `tools/check-migrations.sh` is green. A migration test on both providers seeds every entity of Starting point
      with old values (a request with `TvdbId`, one without, a TMDB, an NFO and a manual collection, items with each
      `AddedAtSource`, a person with and one without `TmdbId`) and asserts the exact new values after `Up`
      (`AlternateIds` text `{"tvdb":"121361"}`, the NFO collection `Provider`/`null`/`null`, changed items with the
      migration `UpdatedAt`) and the exact old values after `Down` (`UpdatedAt` excepted); on SQLite a seeded title is found by search after
      `Up` and after `Down` (triggers intact); `Down` with a request of provider `other` or an item with `AddedAtProvider` `x.y` fails and leaves the
      data unchanged, on both providers.
- [ ] Uniqueness on both providers: a second open recommendation of the same title between the same users, a second
      wish of the same title for the same user, a second person and a second provider collection with the same
      provider key are refused; wish movie `tmdb:603` and show `tmdb:603` are both accepted (host tests).
- [ ] `openapi.json` has no `tmdbId`; the routes are `/discover/{kind}/{catalogueId}`,
      `/discover/{kind}/{catalogueId}/details`, `/discover/watchlist/{kind}/{catalogueId}`; the ten schemas and the
      item view carry `catalogueId`; `CollectionKind` is (`provider`, `manual`, `smart`), `AddedAtSource` is
      (`import`, `provider`, `mTime`, `scan`); `npm run api:check` is green.
- [ ] Discover and requests: wish, request and the request-available notification of movie `tmdb:603` answer
      `catalogueId: "tmdb:603"`; `GET /discover/movie/tmdb:abc` and `/discover/movie/603` answer 400
      `discover.id_invalid`; `GET /discover/movie/other:603` answers 404 like an unknown title;
      `PUT /discover/watchlist` with `catalogueId: "tmdb:"` and `POST /requests` with `catalogueId: "603"` answer 400
      `discover.id_invalid`; view `discover/movie/tmdb:603/request` renders the form with
      `values.catalogueId = "tmdb:603"` (host tests).
- [ ] A show request with tvdb id 121361 sends Sonarr tvdb id 121361 read from `AlternateIds`; a show request
      without `AlternateIds` fails as today (existing `ArrRequestSenderTests` cases green with these values).
- [ ] Recommendations: `POST /recommendations` and `GET /recommendations/recipients?kind=movie&catalogueId=tmdb:603`
      work with the catalogue id, an invalid id answers 400 with today's code (host tests).
- [ ] Items and collections: `GET /items/{movie}` answers `catalogueId: "tmdb:603"` for a movie with tmdb external id
      603 and `null` without one; a TMDB collection answers `kind: "provider"`, `provider: "tmdb"`, an NFO set
      `provider: null`; `POST /collections` with kind `provider` is refused like `tmdb` today (host tests).
- [ ] Added at: the `AddedAtRulesTests` cases keep their expected instants and expect (`Provider`, `snugshelf.arr`)
      and (`Provider`, `snugshelf.nfo`); an item scanned with an *arr date answers `addedAtSource: "provider"`,
      `addedAtProvider: "snugshelf.arr"`; an import that replaces that date leaves (`import`, `null`) (host tests).
- [ ] Metadata refresh links people and collections by provider key: an existing person and an existing TMDB
      collection are reused (count unchanged), an NFO set is found again by `NameKey`; `CatalogueSeenAt` retention
      deletes the rows `DiscoverSeenAt` did (housekeeping tests with the new names).
- [ ] Admin content: `GET /admin/content?sort=catalogueId` orders `tmdb:99` before `tmdb:603` and rows answer
      `catalogueId` (host test).
- [ ] An episode aired notification created before the upgrade is not created again after it (host test with a
      pre-seeded row and today's dedupe key).
- [ ] User export: part `requests` and the social part write `catalogueId: "tmdb:603"` and
      `targetCatalogueId: "tmdb:603"` (export tests with concrete values).
- [ ] WebUI: lint, typecheck and unit tests green; the route test loads `/discover/movie/tmdb:603` and
      `/discover/movie/tmdb%3A603`; the discover detail E2E opens `/discover/movie/tmdb:603`; the a11y E2E visits the
      new form; every renamed text exists in every locale (locale key test).
- [ ] D166 in `docs/OPEN_QUESTIONS.md`; DATA_MODEL, ADDONS.md (2.2 and 6.3 rows marked built, `UserNotification`
      row), REQUESTS, VIEWS.md (with both 8.4 copies, `ViewSchemaTests` green), ARCHITECTURE.md and TESTPLAN section 31
      updated; `src/Snugshelf.Server/Api/CLAUDE.md` under 15k after the split; the roadmap task ticked.
- [ ] `VERIFY_LEVEL=quick node .claude/verify.js` green on the final plan tree; the full `Snugshelf.IntegrationTests`
      run (`dotnet test`, not `verify.js` full) green against a CI-style `postgres:18` on the Docker host
      (`SNUGSHELF_TEST_PG`) and on SQLite.

## Post-merge checks

- The origin/main pipeline of the merge commit is green after the developer's push (ci-watch); then tick the
  pipeline-proven items of TESTPLAN section 31.

## Open questions

None.
