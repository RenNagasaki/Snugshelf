# M8 wave 2: neutral core tables

Implementation plan: [2026-12-18-m8-neutral-core-tables](../plans/2026-12-18-m8-neutral-core-tables.md)

## Goal

The *arr tables, the *arr columns of `MediaRequest` and `YouTubeVideoState` become the provider-neutral core tables of
ADDONS.md 6.3 (`ExternalService`, `ExternalServiceTarget`, `ExternalHolding`, `ExternalPendingAction`, `FeedSource`,
`FeedFollow`, `FeedEntry`, `FeedEntryState`), so the later *arr and YouTube addons store their rows in core structures
without a migration of their own (ADDONS.md 6.1, D159). The core stops naming the *arr kind: library types give a
content kind, deletion through a media manager is `DeleteViaManager`, the rule condition is `managerMonitored`, and the
request workflow sends under `request-send:{serviceId}:{catalogueId}`. Third plan of the serial M8 wave 2 series
(roadmap split of 2026-12-18), after catalogue ids (D166), whose catalogue ids holdings and requests now carry.

**No API change:** every `/api/v1` path, schema and value stays as it is (ADDONS.md 10: first-party addons keep their
paths and values; `deleteViaArr`, `inArrMonitored`, `arrKind`, `kind: "sonarr"`, `is4K`, `qualityProfileId`,
`rootFolderPath`, `tags`, `targetId`, `targetFallback` stay; the request export keeps `quality: "4k"`). This plan's diff
leaves `docs/api/openapi.json`, `web/src/api/schema.gen.ts`, the WebUI and the locales untouched. The change is storage
and core contracts only.

Decisions (session files of 2026-12-18; recorded as the next free decision number, D167 unless a parallel plan took
it first):

1. **Library types give a content kind instead of an *arr kind:** `ILibraryTypeHandler.ArrKind` and `LibraryArrKinds`
   go; a library type's content kind is derived from its registered top-level kinds (D165 (3)). Only the *arr code maps
   content kind `movie` to Radarr and `series` to Sonarr. `LibraryView.arrKind` stays in the API, derived from the
   content kind through that mapping. Rejected: leaving handler `ArrKind` to the arr addon or extension points plan.
2. **Request locks:** sending locks `request-send:{serviceId}:{catalogueId}` (rank 34, the slot of
   `arr-request:{kind}:{tmdbId}`); the duplicate invariant of D146 (4) keeps a title key
   `request-title:{kind}:{catalogueId}` (rank 33) for check-and-insert. An operation resolves the target and its
   service without a lock, takes its locks, and re-resolves before any write (scope 6). D146 (4) is unchanged.
   Rejected: a title-level send key without the service id; amending D146 (4) to "per service".
3. **Holding catalogue ids in a child table** `ExternalHoldingCatalogueId` (holding, provider, key), one row per id
   (`tmdb`, `tvdb`), indexed on (provider, key), because Sonarr entries may lack a TMDB id and holdings are looked up by
   tvdb id. Rejected: two columns plus an `AlternateIds` JSON map like `MediaRequest` (a tvdb lookup would read every
   series holding).
4. **`FeedEntryState.SourceKind`** holds the owning addon id; the carried-over YouTube rows get `snugshelf.youtube`
   (the pattern of `AddedAtProvider`). Rejected: the short kind `youtube`.
5. **Renames inside C# only** (session decision of 2026-12-18): `CleanupAction.DeleteViaManager` keeps the API value
   `deleteViaArr`, the stored value `DeleteViaArr` and the name `DeleteViaArr` in every audit `Detail` and notice text;
   `CleanupConditionFields.ManagerMonitored` keeps the field name `inArrMonitored` in the API, the vocabulary and the
   stored rule JSON, until the arr addon registers them.
6. **Owner ids:** `ExternalService.AddonId` and `FeedSource.AddonId` name the owning addon; *arr services carry
   `snugshelf.arr` (the id of `TransitionalAddedAtProviders.Arr`), their `Kind` is `sonarr` or `radarr`. Child tables
   (targets, holdings, pending actions, follows, entries) belong to their service or source and carry no addon id.
7. **Kept as they are:** ids of the carried-over rows (the webhook URL `/hooks/arr/{instanceId}` configured in Sonarr
   and Radarr keeps working), the Data Protection purpose of the API key, `MediaRequest.Is4K` (ADDONS.md 6.3 lists no
   change; "4K" reads as quality `uhd` on targets), `CleanupAuditAction.DeletedViaArr`, the cleanup audit `Detail.kind`
   values (`Movie`, `Episode`, `Season`, `Series`), the notice codes (`cleanup.unmonitor_pending`,
   `cleanup.rule.arr_changed`, `media_request.send_failed`), the `arr.*` problem codes, the security audit kind
   `ArrWebhookSecretIssued` and every audit `Detail` JSON already written.
8. **Deferred to the feed source extension point (contract 1.3.0):** an export part for `FeedFollow` and for
   `FeedEntryState` rows of other source kinds (no code writes them yet); the YouTube export, unlink and housekeeping
   touch only rows of source kind `snugshelf.youtube`.

## Starting point

`main` at 6050085b (catalogue ids, D166). Inventory of 2026-12-18 (reproducible with
`git grep -lE 'ArrInstance|ArrRequestTarget|ArrLibraryEntr|ArrUnmonitor|YouTubeVideoState|ArrKind|DeleteViaArr|InArrMonitored|RequestTitleIds|JobLockKeys\.ArrRequest|LibraryArrKinds|IArrInstanceChange'`
over `src` and `tests`, migrations excluded; about 75 src and 60 test files):

| Entity today | Columns | Keys, indexes, FKs |
|---|---|---|
| `ArrInstance` | `Kind` (`ArrKind` `Sonarr`/`Radarr`, string 16), `Name` 200, `BaseUrl` 2048, `ApiKeyEncrypted` 4000 (Data Protection purpose `Snugshelf.Integrations.ArrInstance.ApiKey`), `PathMappings` JSON 8000, `RemoveEntryAfterDelete`, `WebhookSecretHash` 512, `CreatedAt`, `Version` | none |
| `ArrRequestTarget` | `ArrInstanceId`, `Kind` (copy of the instance kind), `Name` 200, `Is4K`, `IsDefault`, `QualityProfileId`, `RootFolderPath` 2048, `Tags` JSON 4000, `MinimumAvailability`, `SeriesType`, `SeasonFolders`, `AnimeQualityProfileId`, `AnimeRootFolderPath` 2048, `AnimeTags` JSON 4000, `SearchOnAdd`, `TagRequestsWithUser`, `CreatedAt`, `Version` | FK instance cascade; unique (ArrInstanceId, Name); unique `IX_ArrRequestTarget_DefaultPerKind` (Kind, Is4K) filtered `"IsDefault"` |
| `ArrLibraryEntry` | `ArrInstanceId`, `EntryId` (int), `Kind` (`DiscoverKind`), `TmdbId`, `TvdbId`, `QualityProfileId`, `HeldSeasons` JSON, `SyncedAt` | FK instance cascade; unique (ArrInstanceId, EntryId); (Kind, TmdbId); (Kind, TvdbId) |
| `ArrUnmonitorPending` | `ArrInstanceId`, `Kind` (`ArrUnmonitorKind` `Movie`/`Episode`/`Season`/`Series`), `ArrIds` JSON 20000 (`movieId`, `seriesId`, `seasonNumber`, `episodeIds`), `LibraryId`, `CandidateId`, `CreatedAt`, `Attempts`, `LastError` | FK instance RESTRICT, library and candidate SET NULL; indexes on the three FKs |
| `MediaRequest` | `TargetId`, `QualityProfileId`, `RootFolderPath` 2048, `Tags` JSON 4000, `ArrInstanceId`, `ArrEntryId` (int), `Is4K` | FK target SET NULL, FK instance SET NULL |
| `YouTubeVideoState` | `UserId`, `VideoId` 32, `WatchedAt`, `PositionSeconds`, `UpdatedAt` | FK user cascade; unique (UserId, VideoId); (UpdatedAt) |

- *arr kind: `ILibraryTypeHandler.ArrKind` (movies Radarr, shows Sonarr, `VideoLibrariesModule.cs:30,55`) and
  `LibraryArrKinds.Map` drive which instances cover a library (D145: an instance covers a library when a mapped root
  folder lies under or contains a library folder), the scan date-added lookup (`LibraryScanner.cs:330`), the
  ownership snapshots per kind (`ArrOwnership.cs`), the DryRun move on instance changes (`ArrDependentRules.cs`), the
  default target per (kind, 4K) (`DiscoverService.cs:401`, `RequestService.ArrKindOf`) and `LibraryView.arrKind`.
- Lock `arr-request:{kind}:{tmdbId}` (`JobLockKeys.cs:47-54`, rank 34; rank 33 is free) through
  `RequestTitleIds.LockKey`; callers in `RequestService.cs` at create (:78, taken before the target is resolved at
  :112), approve (:229), retry (:331), send (:391) and cancel (:527); decline takes no lock (version check only). Lock
  acquisition waits without a timeout; a stale version answers 409 `item.conflict` (`RequestService.Conflict<T>()`).
  Docs: ARCHITECTURE.md 418, REQUESTS.md 61, ADDONS.md 123.
- Instance change participants `IArrInstanceChangeParticipant` (`Data/Integrations`): the cleanup one (DryRun of armed
  rules, `arr.instance_busy`) and the library sync one (deletes the instance's entries). Change detection compares the
  stored path mapping text ordinally (`ArrInstanceService.cs:224,230`). Deleting an instance with pending unmonitors
  is refused (`arr.unmonitor_pending`).
- Readers of *arr columns outside `Snugshelf.Integrations`: `Data/Requests/ArrLibraryQueries.cs:60-68` (profile ids of
  targets and 4K requests, in SQL), `Cleanup/Actions/DeleteViaArr/DeleteViaArrAction.cs:220` (`RemoveEntryAfterDelete`);
  Data and Cleanup do not reference Integrations.
- Stored strings: `CleanupRule`/`CleanupRunItem`/`CleanupCandidate.Action` `DeleteViaArr` (`HasConversion<string>`);
  the cleanup audit writes `Detail.action` from `Action.ToString()` (`CleanupCandidates.cs:462`) and notice texts
  interpolate the enum (`CleanupRunner.cs:696`, `CleanupRuleService.cs:172`); rule conditions JSON
  `{"field":"inArrMonitored",...}` (`CleanupConditionFields.InArrMonitored`); API enums camelCase
  (`JsonStringEnumConverter`, `SnugshelfHost.cs:164`).
- `YouTubeVideoState`: written by `YouTubeLibraryService.SetStateAsync`, read by `StatesAsync`, deleted on unlink
  (`YouTubeAccountService.cs:219`), by housekeeping step `youtube` after 180 days, by the user deletion step
  (`SocialUserDeletionStep`, table list enforced by `UserDeletionTableTests`) and exported in part `youTube`
  (`states[]` with `videoId`, `watchedAt`, ...).
- SQLite: EF rebuilds tables at the end of a migration, after every `Sql` step (`src/Snugshelf.Data/CLAUDE.md`), and
  `PRAGMA foreign_keys=ON` (`SqliteProvider.cs:127`) makes `DROP TABLE` fire `ON DELETE` actions. Raw SQL outside
  migrations names none of these tables. No `Item` change in this plan.

## Scope

1. **Entities** (in `Snugshelf.Core/Entities`; lengths in characters):
   - `ExternalService` (replaces `ArrInstance`): `AddonId` 100, `Kind` 32 (the addon's own kind string), `Name` 200,
     `BaseUrl` 2048, `SecretEncrypted` 4000, `Settings` JSON text 16000 (*arr: `pathMappings`,
     `removeEntryAfterDelete`), `WebhookSecretHash` 512, `CreatedAt`, `Version`.
   - `ExternalServiceTarget` (replaces `ArrRequestTarget`): `ServiceId` (cascade), `ContentKind` 16 (`movie`/`series`,
     a copy of the service's content kind for the default index), `Name` 200, `Quality` 16 (`standard`/`uhd`),
     `IsDefault`, `Settings` JSON text 16000 (`qualityProfileId`, `rootFolderPath`, `tags`, `minimumAvailability`,
     `seriesType`, `seasonFolders`, `animeQualityProfileId`, `animeRootFolderPath`, `animeTags`, `searchOnAdd`,
     `tagRequestsWithUser`), `CreatedAt`, `Version`; unique (ServiceId, Name); unique default per (ContentKind, Quality)
     filtered on `IsDefault`.
   - `ExternalHolding` (replaces `ArrLibraryEntry`): `ServiceId` (cascade), `ExternalEntryKey` 200, `ContentKind` 16,
     `QualityKey` 200 (the *arr quality profile id as text), `HeldSeasons`, `SyncedAt`; unique (ServiceId,
     ExternalEntryKey). `ExternalHoldingCatalogueId` (owned rows of a holding, no own id): `HoldingId` (cascade),
     `Provider` 32, `Key` `ExternalId.MaxValueLength`; primary key (HoldingId, Provider), index (Provider, Key).
   - `ExternalPendingAction` (replaces `ArrUnmonitorPending`): `ServiceId` (RESTRICT), `ActionKind` 64 (*arr values
     `unmonitor-movie`, `unmonitor-episode`, `unmonitor-season`, `unmonitor-series`), `Payload` JSON text 20000 (today's
     `ArrIds` content), `LibraryId`, `CandidateId` (both SET NULL), `CreatedAt`, `Attempts`, `LastError`.
   - `MediaRequest`: `ArrInstanceId` -> `ServiceId` (SET NULL), `ArrEntryId` -> `ExternalEntryKey` 200,
     `QualityProfileId`, `RootFolderPath`, `Tags` -> `TargetSettings` JSON text 8000 (the request's overrides, `null`
     when none); `TargetId` references `ExternalServiceTarget` (SET NULL).
   - `FeedSource` (new, empty): `AddonId` 100, `ExternalId` 200, `Title` 500, `ThumbnailUrl` 2048, `FetchState` JSON
     text 8000, `LastFetchedAt`, `FailedRuns`; unique (AddonId, ExternalId). `FeedFollow` (new, empty): `UserId`,
     `LibraryId`, `FeedSourceId` (all cascade), `CreatedAt`; unique (UserId, LibraryId, FeedSourceId). `FeedEntry`
     (new, empty): `FeedSourceId` (cascade), `ExternalId` 200, `Title` 500, `PublishedAt`, `ThumbnailUrl` 2048,
     `FetchedAt`, `UnavailableAt`; unique (FeedSourceId, ExternalId), index (FeedSourceId, PublishedAt).
   - `FeedEntryState` (replaces `YouTubeVideoState`): `UserId` (cascade), `SourceKind` 100, `ExternalId` 200,
     `WatchedAt`, `PositionSeconds`, `UpdatedAt`; unique (UserId, SourceKind, ExternalId), index (UpdatedAt).
   - `ArrKind`, `ArrMinimumAvailability`, `ArrSeriesType` and `ArrUnmonitorKind` stay as C# enums of the *arr code
     (no entity property uses them). The typed settings records (`ArrServiceSettings`, `ArrTargetSettings`,
     `ArrRequestOverrides`, `ArrUnmonitorIds`) and their one serializer live in `src/Snugshelf.Core/Integrations/`
     (Data, Cleanup and Integrations read them) and are the only readers and writers of the JSON columns. The *arr code
     parses entry and quality keys with `int.TryParse` (invariant culture), skips an unparsable key like an unknown
     entry, and sorts ids as numbers.
2. **Migration `NeutralCoreTables`** (both providers, `tools/add-migration.sh`): create the new tables, copy every row
   with its id (`Kind` lowercased, `AddonId` `snugshelf.arr`, settings JSON whose **parsed value** equals the C#
   record (text form free), `Quality` from `Is4K`, content kind from the *arr kind or `DiscoverKind`, holding catalogue
   id rows from `TmdbId` and `TvdbId`, entry and quality keys as decimal text, `ActionKind` from `ArrUnmonitorKind`,
   `FeedEntryState` with `SourceKind` `snugshelf.youtube`), then drop the old tables and columns. On SQLite no
   `DROP TABLE` of a referenced table may fire `ON DELETE SET NULL` on `MediaRequest`: `MediaRequest` is rebuilt by
   hand in `Sql` before any drop, in `Up` after the new service and target tables are filled and in `Down` after the
   old tables are restored; `MediaRequest.TargetId` and `ServiceId` keep their values, and the hand-built table, its
   FKs and indexes equal those of a freshly created database (schema comparison in the migration test). `Down` restores the exact old rows and refuses (fails,
   nothing changed) when a row cannot be represented in the old schema: a service of another addon or kind or with
   settings over the old lengths, a target with another content kind or quality, without `qualityProfileId` or
   `rootFolderPath`, or with settings over the old lengths, a request override over the old lengths, a holding with a
   non-numeric entry or quality key or a catalogue provider other than `tmdb`/`tvdb`, a pending action of an unknown
   kind, a `FeedEntryState` of another source kind or with an `ExternalId` longer than 32, or any row in `FeedSource`,
   `FeedFollow` or `FeedEntry`. Unknown extra keys in settings JSON are refused by the same guard.
3. **Content kind instead of *arr kind:** a core helper gives a library type's content kind (the single content kind of
   its top-level kinds; none, or more than one, = no content kind, so no media manager covers it). The *arr code maps
   `movie` <-> Radarr and `series` <-> Sonarr; coverage, ownership, date-added lookup, DryRun move and default targets
   work per content kind. `LibraryView.arrKind` is derived through the same mapping (unchanged values).
4. **`DeleteViaManager` and `managerMonitored`** (decision 5): enum member and condition constant renamed in C#; the
   API value (`deleteViaArr`), the stored value and every audit or notice text keep `DeleteViaArr` through one pinned
   name (`JsonStringEnumMemberName` plus an explicit EF value conversion, or an OpenAPI schema transformer if the
   generator ignores the attribute); the vocabulary field name stays `inArrMonitored`.
5. **Service change participants:** `IArrInstanceChangeParticipant` becomes `IExternalServiceChangeParticipant` with the
   service's addon id, kind and content kind; both participants keep their behaviour; change detection compares parsed
   settings values, never the stored text (D145 (4): DryRun only on a real change); deleting a service with pending
   actions is refused with today's code.
6. **Request locks:** `JobLockKeys.RequestTitle(kind, catalogueId)` = `request-title:{kind}:{catalogueId}` (rank 33)
   and `JobLockKeys.RequestSend(serviceId, catalogueId)` = `request-send:{serviceId}:{catalogueId}` (rank 34);
   `ArrRequest`, its prefix and `RequestTitleIds.LockKey` are removed. Protocol:
   - **Create:** resolve the target and its service without a lock; take `media-request-user`, `request-title` and
     `request-send` of that service together (rank order); re-resolve right after acquiring and before any read for the
     checks; if the service differs, release and start over. After 3 rounds the create answers 409 `item.conflict` and
     writes nothing. Without a resolvable target the create takes `media-request-user` and `request-title` only and
     answers today's `media_request.no_target`.
   - **Approve:** the same with the decision's target (`request-title` only when the seasons change); the service check
     happens before any write.
   - **Retry and send** (`RetryAsync` with its `Failed` -> `Approved` write, `ResendAsync`, the send after approve):
     `request-send` of the re-resolved service, the service check before the retry's write; inside the lock the send
     goes out only when the re-resolved service equals the locked one, otherwise the row stays `Approved` for the next
     resend (no *arr call). Without a resolvable target they answer today's `media_request.no_target` without a send
     lock.
   - **Cancel:** `request-send` of the resolved service; without a resolvable target no lock (nothing can be sent);
     **decline** stays lock-free (version check only), as today.
   - The window in which an admin deletes a target or moves a default between the re-resolve and the send is accepted
     (the conditional version updates detect it); a movie and a show with the same catalogue id on one service only
     serialize more.
7. **Holdings:** the library sync writes `ExternalHolding` with its catalogue id rows and rewrites them when the ids of
   an entry change; Discover and the request flow read held titles by (content kind, `tmdb` key) and by `tvdb` key
   through `ExternalHoldingCatalogueId`; the derived quality (D148, incl. the profile of a sent or available 4K request
   read from `TargetSettings`) is unchanged. The `tvdb` provider id becomes a transitional constant in Core next to
   `TransitionalCatalogue`.
8. **Feeds and YouTube:** YouTube video states read and write `FeedEntryState` with source kind `snugshelf.youtube`
   (API, housekeeping step `youtube` with its 180 days, unlink, export part `youTube` with unchanged keys; each filters
   by that source kind). `FeedEntryState` and `FeedFollow` are in the user deletion step's table list and deleted with
   the user; `FeedFollow` rows go with their library and source (FK cascade). No code writes `FeedSource`,
   `FeedFollow` or `FeedEntry` yet.
9. **Docs:** the decision (D167 or the next free number), DATA_MODEL, ADDONS.md 2.2 and 6.3 (rows marked built),
   ARCHITECTURE.md lock catalogue (rows 33 and 34), REQUESTS, DELETION_RULES, TESTPLAN with a new section for this plan
   and its mixed states, CLAUDE.md of touched units.

## Out of scope

- Any `/api/v1` change, `openapi.json`, `schema.gen.ts`, WebUI, locale texts (Goal).
- Moving *arr code (`IArrClient`, `ArrOwnershipResolver`, `ArrPaths`, `ArrLibraryRules`) out of `Snugshelf.Core`, the
  media manager and request backend interfaces, `ServerSettings.ArrOwnershipCheckedAt`, the audit kind
  `ArrWebhookSecretIssued` (arr addon plan and contract 1.3.0).
- `YouTubeAccountLink`, `YouTubeChannelMute`, `YouTubeSeenVideo`, the YouTube `ServerSettings`, the job kinds
  `youtube-feeds` and `anime-mapping`, notification kinds (YouTube and tmdb addon plans).
- An export part for feed follows and non-YouTube feed states (decision 8).
- Renaming `MediaRequest.Is4K`, `CleanupAuditAction.DeletedViaArr`, notice and problem codes (decision 7).
- Addon extension points (contract 1.3.0), the four first-party addon plans, "Addon installation and updates",
  settings forms (wave 3), the PostgresFixture backlog item.

## Acceptance criteria

- [ ] No entity, property, `DbSet` or index named `ArrInstance`, `ArrRequestTarget`, `ArrLibraryEntry`,
      `ArrUnmonitorPending`, `YouTubeVideoState`, `ArrInstanceId`, `ArrEntryId` remains, and `MediaRequest` has no
      `QualityProfileId`, `RootFolderPath` or `Tags` (model snapshot of both providers); `ILibraryTypeHandler.ArrKind`,
      `LibraryArrKinds`, `JobLockKeys.ArrRequest`, `CleanupAction.DeleteViaArr` and
      `CleanupConditionFields.InArrMonitored` no longer exist (source scan in the architecture tests with a negative
      control; whole-word tokens, so the kept DTOs `YouTubeVideoStateInput`/`YouTubeVideoStateView`, the operation id
      `setYouTubeVideoState` and the stored JSON property `arrEntryId` of `CleanupDeletedFile` do not match).
- [ ] Migration `NeutralCoreTables` exists for both providers, created with `tools/add-migration.sh`;
      `tools/check-migrations.sh` is green. A migration test on both providers seeds a Sonarr instance (path mappings
      with a root folder `/media/Kinderfilme & Maerchen` and one with a non-ASCII character, remove entry after delete,
      webhook hash, an API key protected with the host's protector) with a standard and a 4K default target (anime
      fields, tags), a Radarr instance with a target (minimum availability), a movie holding with `TmdbId`, a show
      holding with `TmdbId` and `TvdbId`, a show holding with only `TvdbId`, a pending unmonitor of each kind, a request
      with overrides and a chosen target and one without overrides, and two YouTube video states, and asserts after
      `Up` the exact new values (ids kept, `AddonId` `snugshelf.arr`, `Kind` `sonarr`, `Quality` `uhd`, settings JSON
      equal as parsed JSON and as typed record, catalogue id rows, `ExternalEntryKey` `"42"`, `ActionKind`
      `unmonitor-season`, `TargetSettings` `null` for the request without overrides, the request's `TargetId` = the
      seeded target id and `ServiceId` = the seeded instance id, `SourceKind` `snugshelf.youtube`) and after `Down`
      the exact old rows incl. `MediaRequest.TargetId` and `ArrInstanceId`. One table-driven `Down` refusal test per
      guard branch of scope 2 fails the migration and leaves every row count unchanged, on both providers; on SQLite
      the `MediaRequest` schema after `Up` equals a fresh database's; the new guard's SQLite check constraint is named
      after the migration, so its message differs from older guards. The older upgrade tests that roll back across
      `NeutralCoreTables` (`CatalogueIdsMigrationTests`, `ArrOwnershipUpgradeTests`,
      `YouTubeAccountLinkMigrationTests`) seed and read the replaced tables through old-schema SQL instead of removed
      entity types and stay green.
- [ ] This plan's diff leaves `docs/api/openapi.json` and `web/src/api/schema.gen.ts` unchanged: the Debug build
      regenerates `openapi.json` identical to the merge base with `main` (incl. `CleanupAction` = `notifyOnly`,
      `moveToTrash`, `deleteViaArr`, `deleteFiles`); `npm run api:check` is green.
- [ ] Old-schema rows with known values, migrated and served by a `TestHost` on that database (one shared harness),
      answer the literal expected views: `GET /integrations/arr/{id}` of the Sonarr instance `kind: "sonarr"`, the
      seeded path mappings, `removeEntryAfterDelete: true`, targets with `is4K` false and true, `qualityProfileId` 4
      and 7, `animeQualityProfileId` 9, `tags` [1, 2]; `POST /integrations/arr/{id}/test` against the fake *arr answers
      `ok: true` (the API key still decrypts); `POST /hooks/arr/{instanceId}` with the seeded secret is accepted;
      `GET /requests/{id}` answers `qualityProfileId` 9, `rootFolderPath` `/movies4k`, `tags` [3], `targetId` = the
      seeded target, `targetFallback: false`; a `PUT /integrations/arr/{id}` that only renames the Sonarr service leaves
      an armed `deleteViaArr` rule armed and keeps the holdings (host tests).
- [ ] Creating, editing and deleting instances and targets through the API writes `ExternalService` and
      `ExternalServiceTarget` rows with `AddonId` `snugshelf.arr` and `Kind` `radarr`; saving a second default target of
      the same content kind and quality clears the first one's `IsDefault` as today (one default per content kind and
      quality, also across services, the cleared target's `Version` up by 1); deleting a service with a pending action answers
      409 `arr.unmonitor_pending` (host tests).
- [ ] Content kind: the movies library type gives content kind `movie`, shows `series`, clips none (unit test); a
      Radarr instance covers a movie library and not a show library; `GET /libraries/{id}` answers `arrKind: "radarr"`
      for movies, `"sonarr"` for shows and `null` for clips (host tests).
- [ ] Locks: `JobLockKeys.RequestTitle` builds `request-title:movie:tmdb:603` with rank 33 and `RequestSend` builds
      `request-send:<service guid>:tmdb:603` with rank 34 (unit tests; the kind segment is the `DiscoverKind` value
      `movie` or `show`). With test hooks between resolve and lock and before the insert (after the duplicate checks),
      and an `IJobLock` decorator that signals when a create waits: two concurrent creates of movie `tmdb:603` in
      standard quality by two different users with the advanced right, one to the default target on service A and one
      to a chosen standard target on service B, the first held before its insert until the second waits on a lock,
      produce exactly one request and one `media_request.duplicate`, and the same test fails when `request-title` is
      left out (checked once by the implementer, noted in the report); a retry of a failed request whose target now
      resolves to another service sends there; a create
      whose default target moves to another service between resolve and lock sends to the new service; a hook that
      moves the default on every round makes the create answer 409 `item.conflict` with no row written; a send whose
      re-resolved service differs from the locked one makes no *arr call and leaves the request `Approved` (host
      tests).
- [ ] Holdings: the library sync stores a Sonarr series with tmdb 1399 and tvdb 121361 as one holding with two
      catalogue id rows and a series with only tvdb 999 with one; a second sync run in which series 999 gains tmdb 555
      leaves one holding with the rows `tmdb:555` and `tvdb:999`, a run in which it loses tvdb 999 leaves one row;
      entry keys `"9"` and `"10"` are sorted as numbers; with a standard target (profile 4), a 4K target (profile 7), a
      holding with quality key `"9"` and a sent 4K request with `TargetSettings` `{"qualityProfileId":9}` on that
      service Discover answers `uhd` requested and `standard` none for `tmdb:1399`, without the request `standard`
      requested; `HeldForTitle` finds the tvdb-only series by tvdb 999; a holding older than 24 hours is ignored (host
      and unit tests).
- [ ] Deletion through a media manager: a rule with action `deleteViaArr` is stored as `DeleteViaArr` (rule, run item
      and candidate), answered as `deleteViaArr`, and executes through the owning Sonarr instance; the candidate's
      audit row has `Detail.action` `DeleteViaArr`; after the files are deleted an `ExternalPendingAction` with
      `ActionKind` `unmonitor-episode` and the episode ids in `Payload` is written and removed after a successful
      unmonitor, with the audit `Detail.kind` `Episode`; a rule with `{"field":"inArrMonitored","op":"=","value":true}`
      still matches only monitored items; `web-contract.json` is unchanged (host and unit tests).
- [ ] Service change: changing a Sonarr service's base URL moves the armed rules of series libraries to DryRun with
      `cleanup.rule.arr_changed` and deletes the service's holdings; a running candidate answers 409
      `arr.instance_busy` (host tests).
- [ ] YouTube states: `PUT /youtube/libraries/{libraryId}/videos/{videoId}/state` writes a `FeedEntryState` with
      `SourceKind` `snugshelf.youtube`; the library view reads it back; unlink deletes the user's rows of that source
      kind and keeps a seeded row of source kind `x.y`; housekeeping deletes a YouTube state of 181 days, keeps one of
      179 days and keeps a 181-day state of source kind `x.y`; the export part `youTube` writes `states[]` with today's
      keys and values; deleting the user deletes the user's `FeedEntryState` and `FeedFollow` rows (host tests).
- [ ] Feed tables: a `FeedFollow` is deleted with its library, its user and its source; a second follow of the same
      (user, library, source) and a second entry with the same (source, external id) are refused, on both providers
      (host tests).
- [ ] The decision recorded in `docs/OPEN_QUESTIONS.md`; DATA_MODEL, ADDONS.md 2.2 and 6.3 (rows marked built),
      ARCHITECTURE.md (lock catalogue rows 33 and 34), REQUESTS, DELETION_RULES and the new TESTPLAN section updated;
      touched CLAUDE.md files within their budget; the roadmap task ticked.
- [ ] `VERIFY_LEVEL=quick node .claude/verify.js` green on the final plan tree; the full `Snugshelf.IntegrationTests`
      run (`dotnet test`, not `verify.js` full) green against a CI-style `postgres:18` on the Docker host
      (`SNUGSHELF_TEST_PG`) and on SQLite.

## Post-merge checks

- The origin/main pipeline of the merge commit is green after the developer's push (ci-watch); then tick the
  pipeline-proven items of the new TESTPLAN section.

## Open questions

None.
