---
title: "M8 wave 2: neutral core tables"
status: active
roadmap: "Neutral core tables: `ExternalService`, `ExternalServiceTarget`, `ExternalHolding` (with catalogue ids), `ExternalPendingAction` replace the *arr tables and the *arr columns of `MediaRequest`; `FeedSource`, `FeedFollow`, `FeedEntry` (new, empty) and `FeedEntryState` (replaces `YouTubeVideoState`; the other Feedback J YouTube tables move with the YouTube addon); `DeleteViaManager` and `managerMonitored` inside the core (API values `deleteViaArr`, `inArrMonitored` kept for the *arr addon), request lock `request-send:{serviceId}:{catalogueId}`; migrations for both providers with the data carried over"
roadmap_reason: 
claims: [docs/features/DELETION_RULES.md, docs/features/REQUESTS.md, docs/features/VIEWS.md, src/Snugshelf.Core/Cleanup/CleanupConditions.cs, src/Snugshelf.Core/Cleanup/CleanupContracts.cs, src/Snugshelf.Core/Cleanup/CleanupVocabulary.cs, src/Snugshelf.Core/Data/JobLockKeys.cs, src/Snugshelf.Core/Entities/ArrInstance.cs, src/Snugshelf.Core/Entities/ArrLibraryEntry.cs, src/Snugshelf.Core/Entities/ArrRequestTarget.cs, src/Snugshelf.Core/Entities/Cleanup.cs, src/Snugshelf.Core/Entities/MediaRequest.cs, src/Snugshelf.Core/Entities/YouTube.cs, src/Snugshelf.Core/Entities/External*.cs, src/Snugshelf.Core/Entities/Feed*.cs, src/Snugshelf.Core/Integrations/**, src/Snugshelf.Core/Jobs/JobContracts.cs, src/Snugshelf.Core/Libraries/**, src/Snugshelf.Core/Paths/PathMapping.cs, src/Snugshelf.Core/Requests/**, src/Snugshelf.Core/Items/Kinds/**, src/Snugshelf.Data/SnugshelfDbContext.cs, src/Snugshelf.Data/Cleanup/**, src/Snugshelf.Data/Configurations/CleanupConfigurations.cs, src/Snugshelf.Data/Configurations/LibraryConfigurations.cs, src/Snugshelf.Data/Configurations/RequestConfigurations.cs, src/Snugshelf.Data/Configurations/SocialConfigurations.cs, src/Snugshelf.Data/Configurations/External*.cs, src/Snugshelf.Data/Configurations/Feed*.cs, src/Snugshelf.Data/Export/SocialExportParts.cs, src/Snugshelf.Data/Integrations/**, src/Snugshelf.Data/Requests/**, src/Snugshelf.Data/Users/SocialUserDeletionStep.cs, src/Snugshelf.Data.Postgres/Migrations/**, src/Snugshelf.Data.Sqlite/Migrations/**, src/Snugshelf.Cleanup/**, src/Snugshelf.Integrations/**, src/Snugshelf.LibraryTypes.Video/VideoLibrariesModule.cs, src/Snugshelf.Metadata/Discover/**, src/Snugshelf.Scanning/LibraryScanner.cs, src/Snugshelf.Server/Api/ArrEndpoints.cs, src/Snugshelf.Server/Api/YouTubeEndpoints.cs, src/Snugshelf.Server/Libraries/LibraryService.cs, src/Snugshelf.Server/Views/Enrichment/ModelActions.cs, src/Snugshelf.Server/Views/Enrichment/YouTubeEnrichers.cs, tests/Snugshelf.ArchitectureTests/ItemVisibilityTests.cs, tests/Snugshelf.ArchitectureTests/NeutralCoreTables*, tests/Snugshelf.Cleanup.Tests/**, tests/Snugshelf.Core.Tests/CleanupContractsTests.cs, tests/Snugshelf.Core.Tests/Integrations/**, tests/Snugshelf.Core.Tests/Requests/**, tests/Snugshelf.Core.Tests/YouTube/**, tests/Snugshelf.Core.Tests/Kinds/**, tests/Snugshelf.Data.Tests/JobLockKeysTests.cs, tests/Snugshelf.IntegrationTests/Arr/**, tests/Snugshelf.IntegrationTests/Cleanup/**, tests/Snugshelf.IntegrationTests/Requests/**, tests/Snugshelf.IntegrationTests/YouTube/**, tests/Snugshelf.IntegrationTests/Feeds/**, tests/Snugshelf.IntegrationTests/Addons/RegistryTests.cs, tests/Snugshelf.IntegrationTests/Benchmarks/ArrBulkBenchmark.cs, tests/Snugshelf.IntegrationTests/Libraries/LibraryTests.cs, tests/Snugshelf.IntegrationTests/Metadata/DiscoverTests.cs, tests/Snugshelf.IntegrationTests/Migrations/**, tests/Snugshelf.IntegrationTests/Purge/SocialRowsTests.cs, tests/Snugshelf.IntegrationTests/Scanning/ScanHarness.cs, tests/Snugshelf.IntegrationTests/Scanning/ScanTests.cs, tests/Snugshelf.IntegrationTests/Views/Enrichment/RawRequestEnrichmentTests.cs, tests/Snugshelf.IntegrationTests/Views/Routes/Browse/DiscoverViewTests.cs, tests/Snugshelf.IntegrationTests/Import/Export/**, tests/Snugshelf.IntegrationTests/Users/**, tests/Snugshelf.Integrations.Tests/**, tests/Snugshelf.LibraryTypes.Video.Tests/**, tests/Snugshelf.IntegrationTests/Database/TestHost.cs, src/Snugshelf.Server/SnugshelfHost.cs, src/Snugshelf.Core/Catalogue/TransitionalCatalogue.cs]
shared: [docs/ROADMAP.md, CLAUDE.md, docs/README.md, src/Snugshelf.Core/CLAUDE.md, src/Snugshelf.Data/CLAUDE.md, src/Snugshelf.Data/Cleanup/CLAUDE.md, src/Snugshelf.Cleanup/CLAUDE.md, src/Snugshelf.Integrations/CLAUDE.md, src/Snugshelf.Integrations/Requests/CLAUDE.md, src/Snugshelf.Metadata/Discover/CLAUDE.md, src/Snugshelf.Scanning/CLAUDE.md, src/Snugshelf.Server/CLAUDE.md, src/Snugshelf.Server/Users/CLAUDE.md, src/Snugshelf.Server/Views/Enrichment/CLAUDE.md, src/CLAUDE.md, tests/CLAUDE.md, docs/features/ADDONS.md, docs/OPEN_QUESTIONS.md, docs/ARCHITECTURE.md, docs/release/TESTPLAN.md, docs/features/DATA_MODEL.md, src/Snugshelf.Cleanup/Actions/CLAUDE.md, src/Snugshelf.Cleanup/Rules/CLAUDE.md, src/Snugshelf.Cleanup/Runs/CLAUDE.md, src/Snugshelf.Integrations/YouTube/CLAUDE.md]
depends_on: []
migrations: true
---

# M8 wave 2: neutral core tables

Work package: [2026-12-18-m8-neutral-core-tables](../workpackages/2026-12-18-m8-neutral-core-tables.md)

## Linked roadmap task

<!-- generated by plan-cli from the frontmatter, do not edit -->
- Neutral core tables: `ExternalService`, `ExternalServiceTarget`, `ExternalHolding` (with catalogue ids), `ExternalPendingAction` replace the *arr tables and the *arr columns of `MediaRequest`; `FeedSource`, `FeedFollow`, `FeedEntry` (new, empty) and `FeedEntryState` (replaces `YouTubeVideoState`; the other Feedback J YouTube tables move with the YouTube addon); `DeleteViaManager` and `managerMonitored` inside the core (API values `deleteViaArr`, `inArrMonitored` kept for the *arr addon), request lock `request-send:{serviceId}:{catalogueId}`; migrations for both providers with the data carried over

## Claimed files

<!-- generated by plan-cli from the frontmatter, do not edit -->
- `docs/features/DELETION_RULES.md`
- `docs/features/REQUESTS.md`
- `docs/features/VIEWS.md`
- `src/Snugshelf.Core/Cleanup/CleanupConditions.cs`
- `src/Snugshelf.Core/Cleanup/CleanupContracts.cs`
- `src/Snugshelf.Core/Cleanup/CleanupVocabulary.cs`
- `src/Snugshelf.Core/Data/JobLockKeys.cs`
- `src/Snugshelf.Core/Entities/ArrInstance.cs`
- `src/Snugshelf.Core/Entities/ArrLibraryEntry.cs`
- `src/Snugshelf.Core/Entities/ArrRequestTarget.cs`
- `src/Snugshelf.Core/Entities/Cleanup.cs`
- `src/Snugshelf.Core/Entities/MediaRequest.cs`
- `src/Snugshelf.Core/Entities/YouTube.cs`
- `src/Snugshelf.Core/Entities/External*.cs`
- `src/Snugshelf.Core/Entities/Feed*.cs`
- `src/Snugshelf.Core/Integrations/**`
- `src/Snugshelf.Core/Jobs/JobContracts.cs`
- `src/Snugshelf.Core/Libraries/**`
- `src/Snugshelf.Core/Paths/PathMapping.cs`
- `src/Snugshelf.Core/Requests/**`
- `src/Snugshelf.Core/Items/Kinds/**`
- `src/Snugshelf.Data/SnugshelfDbContext.cs`
- `src/Snugshelf.Data/Cleanup/**`
- `src/Snugshelf.Data/Configurations/CleanupConfigurations.cs`
- `src/Snugshelf.Data/Configurations/LibraryConfigurations.cs`
- `src/Snugshelf.Data/Configurations/RequestConfigurations.cs`
- `src/Snugshelf.Data/Configurations/SocialConfigurations.cs`
- `src/Snugshelf.Data/Configurations/External*.cs`
- `src/Snugshelf.Data/Configurations/Feed*.cs`
- `src/Snugshelf.Data/Export/SocialExportParts.cs`
- `src/Snugshelf.Data/Integrations/**`
- `src/Snugshelf.Data/Requests/**`
- `src/Snugshelf.Data/Users/SocialUserDeletionStep.cs`
- `src/Snugshelf.Data.Postgres/Migrations/**`
- `src/Snugshelf.Data.Sqlite/Migrations/**`
- `src/Snugshelf.Cleanup/**`
- `src/Snugshelf.Integrations/**`
- `src/Snugshelf.LibraryTypes.Video/VideoLibrariesModule.cs`
- `src/Snugshelf.Metadata/Discover/**`
- `src/Snugshelf.Scanning/LibraryScanner.cs`
- `src/Snugshelf.Server/Api/ArrEndpoints.cs`
- `src/Snugshelf.Server/Api/YouTubeEndpoints.cs`
- `src/Snugshelf.Server/Libraries/LibraryService.cs`
- `src/Snugshelf.Server/Views/Enrichment/ModelActions.cs`
- `src/Snugshelf.Server/Views/Enrichment/YouTubeEnrichers.cs`
- `tests/Snugshelf.ArchitectureTests/ItemVisibilityTests.cs`
- `tests/Snugshelf.ArchitectureTests/NeutralCoreTables*`
- `tests/Snugshelf.Cleanup.Tests/**`
- `tests/Snugshelf.Core.Tests/CleanupContractsTests.cs`
- `tests/Snugshelf.Core.Tests/Integrations/**`
- `tests/Snugshelf.Core.Tests/Requests/**`
- `tests/Snugshelf.Core.Tests/YouTube/**`
- `tests/Snugshelf.Core.Tests/Kinds/**`
- `tests/Snugshelf.Data.Tests/JobLockKeysTests.cs`
- `tests/Snugshelf.IntegrationTests/Arr/**`
- `tests/Snugshelf.IntegrationTests/Cleanup/**`
- `tests/Snugshelf.IntegrationTests/Requests/**`
- `tests/Snugshelf.IntegrationTests/YouTube/**`
- `tests/Snugshelf.IntegrationTests/Feeds/**`
- `tests/Snugshelf.IntegrationTests/Addons/RegistryTests.cs`
- `tests/Snugshelf.IntegrationTests/Benchmarks/ArrBulkBenchmark.cs`
- `tests/Snugshelf.IntegrationTests/Libraries/LibraryTests.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/DiscoverTests.cs`
- `tests/Snugshelf.IntegrationTests/Migrations/**`
- `tests/Snugshelf.IntegrationTests/Purge/SocialRowsTests.cs`
- `tests/Snugshelf.IntegrationTests/Scanning/ScanHarness.cs`
- `tests/Snugshelf.IntegrationTests/Scanning/ScanTests.cs`
- `tests/Snugshelf.IntegrationTests/Views/Enrichment/RawRequestEnrichmentTests.cs`
- `tests/Snugshelf.IntegrationTests/Views/Routes/Browse/DiscoverViewTests.cs`
- `tests/Snugshelf.IntegrationTests/Import/Export/**`
- `tests/Snugshelf.IntegrationTests/Users/**`
- `tests/Snugshelf.Integrations.Tests/**`
- `tests/Snugshelf.LibraryTypes.Video.Tests/**`
- `tests/Snugshelf.IntegrationTests/Database/TestHost.cs`
- `src/Snugshelf.Server/SnugshelfHost.cs`
- `src/Snugshelf.Core/Catalogue/TransitionalCatalogue.cs`

Shared (bottleneck) files, change sparingly:
- `docs/ROADMAP.md`
- `CLAUDE.md`
- `docs/README.md`
- `src/Snugshelf.Core/CLAUDE.md`
- `src/Snugshelf.Data/CLAUDE.md`
- `src/Snugshelf.Data/Cleanup/CLAUDE.md`
- `src/Snugshelf.Cleanup/CLAUDE.md`
- `src/Snugshelf.Integrations/CLAUDE.md`
- `src/Snugshelf.Integrations/Requests/CLAUDE.md`
- `src/Snugshelf.Metadata/Discover/CLAUDE.md`
- `src/Snugshelf.Scanning/CLAUDE.md`
- `src/Snugshelf.Server/CLAUDE.md`
- `src/Snugshelf.Server/Users/CLAUDE.md`
- `src/Snugshelf.Server/Views/Enrichment/CLAUDE.md`
- `src/CLAUDE.md`
- `tests/CLAUDE.md`
- `docs/features/ADDONS.md`
- `docs/OPEN_QUESTIONS.md`
- `docs/ARCHITECTURE.md`
- `docs/release/TESTPLAN.md`
- `docs/features/DATA_MODEL.md`
- `src/Snugshelf.Cleanup/Actions/CLAUDE.md`
- `src/Snugshelf.Cleanup/Rules/CLAUDE.md`
- `src/Snugshelf.Cleanup/Runs/CLAUDE.md`
- `src/Snugshelf.Integrations/YouTube/CLAUDE.md`

Changes migrations: only one claimed plan with migrations at a time.

## Tasks

Common rules for every agent: follow the global baseline and `src/CLAUDE.md`; stay inside the owned files; working
commits allowed, never touch `main`, never push; migrations only via `tools/add-migration.sh`; no Docker outside the
context `docker-host`; build and test parallelism at most floor(0.8 x cores / agents of the wave); end with
`VERIFY_LEVEL=quick node .claude/verify.js` green (T1a and T1b excepted: the solution builds after T1b, the tests run
after T1c); stop every background shell before the final report. No task changes `docs/api/openapi.json`,
`web/src/api/schema.gen.ts`, a WebUI file or a locale file: if a regenerated `openapi.json` differs from the merge
base, the C# change is wrong (work package criterion 3). Wave 4 agents change no contract (entity, DTO, interface
signature, test harness, generated file) that T1a to T1c set; if one is needed, stop and report it instead.

T1a, T1b and T1c run one after another on the plan branch (one serial chain, split for the size of one agent's
context); each owns every claimed file, the docs of T5 excepted. They run as background agents in the plan worktree;
the main session stays in the main checkout, so its stop hook verifies a green tree while the plan branch is red
between T1a and T1c.

### T1a: Entities, settings records, configurations and the pinned names
- Goal: the entities, settings records and configurations of work package scope 1, the lock key builders and the pinned `DeleteViaManager`/`ManagerMonitored` names, with every reference to a renamed or removed symbol renamed mechanically (a compile pass may still fail on behaviour T1b rewires).
- Owns: every claimed file (serial chain).
- Depends on: none
- Verify: the project `Snugshelf.Core` builds; the remaining compile errors are listed in the report for T1b.
- Brief:
  1. Entities in `src/Snugshelf.Core/Entities/` as work package scope 1: `ExternalService.cs` (with `ExternalServiceTarget`), `ExternalHolding.cs` (with `ExternalHoldingCatalogueId`, no `Entity` base, composite key; `MaxAge` 24 h), `ExternalPendingAction` in `Cleanup.cs` in place of `ArrUnmonitorPending`, `Feeds.cs` (`FeedSource`, `FeedFollow`, `FeedEntry`, `FeedEntryState` with length constants); delete `ArrInstance.cs`, `ArrRequestTarget.cs`, `ArrLibraryEntry.cs` and `YouTubeVideoState`. Quality and content kind values as string constants (`ExternalQuality.Standard`/`Uhd`; content kinds lowercase from the `ContentKind` enum). Transitional constants (each with a two-line comment naming the addon plan that removes it): `TransitionalArr.AddonId` (= `TransitionalAddedAtProviders.Arr`, no second literal), `Sonarr`, `Radarr`; `TransitionalCatalogue.TvdbProviderId = "tvdb"` next to the tmdb constant (replaces `RequestTitleIds.Tvdb`); `TransitionalFeeds.YouTubeSourceKind = "snugshelf.youtube"`.
  2. `src/Snugshelf.Core/Integrations/ArrSettings.cs`: the enums `ArrKind`, `ArrMinimumAvailability`, `ArrSeriesType`, `ArrUnmonitorKind` (moved from the entities), the records `ArrServiceSettings`, `ArrTargetSettings`, `ArrRequestOverrides`, `ArrUnmonitorIds` (moved from `Cleanup/Actions/DeleteViaArr/ArrUnmonitor.cs`), one serializer (`JsonSerializerDefaults.Web`, camelCase string enums, nulls omitted), `Parse`/`Write` per record and a parsed-value equality used by change detection.
  3. `CleanupAction.DeleteViaManager` with `[JsonStringEnumMemberName("deleteViaArr")]`, an explicit EF value conversion storing `DeleteViaArr`, and one helper giving the pinned name for audit `Detail.action` (`CleanupCandidates.cs:462`) and notice texts (`CleanupRunner.cs:696`, `CleanupRuleService.cs:172`); `CleanupConditionFields.ManagerMonitored = "inArrMonitored"` replaces `InArrMonitored`; rename every reference.
  4. Configurations `ExternalServiceConfigurations.cs` and `FeedConfigurations.cs` with keys, FKs, lengths and indexes of scope 1 (table names equal to the class names, default filter `"IsDefault"`); `MediaRequest` in `RequestConfigurations.cs`; remove the old configurations; `DbSet`s `ExternalServices`, `ExternalServiceTargets`, `ExternalHoldings`, `ExternalHoldingCatalogueIds`, `ExternalPendingActions`, `FeedSources`, `FeedFollows`, `FeedEntries`, `FeedEntryStates`.
  5. `JobLockKeys.RequestTitle(DiscoverKind, CatalogueId)` (rank 33) and `RequestSend(Guid, CatalogueId)` (rank 34); `ArrRequest` and its prefix are removed here (T1b switches the callers).

### T1b: Every consumer on the new contracts
- Goal: content kind helper, `IExternalServiceChangeParticipant`, the request-lock test seam, the interim title lock, and every reader and writer compiling and behaving as before on the new entities, until the whole solution builds without warnings.
- Owns: every claimed file (serial chain).
- Depends on: T1a
- Verify: `dotnet build Snugshelf.slnx` without warnings; the Debug build regenerates `openapi.json` identical to the merge base (incl. `CleanupAction` with `deleteViaArr`; if the generator ignores `JsonStringEnumMemberName` under the global camelCase converter, add a schema transformer and a per-type converter for `CleanupAction` in `SnugshelfHost.cs` after the `ItemKind` pattern).
- Brief:
  1. Content kind: `LibraryContentKinds.Of(handler)` and a map over all handlers in `src/Snugshelf.Core/Libraries/` per scope 3; remove `ILibraryTypeHandler.ArrKind`, `LibraryArrKinds` and the two overrides in `VideoLibrariesModule`; the *arr mapping (`ArrKinds.ForContent`, `ContentOf`, `ToKey`, `Parse`) in `src/Snugshelf.Core/Integrations/`; every consumer (`ArrLibraryFolders`, `ArrDependentRules`, `CleanupMatcher`, `ArrOwnership*`, `IArrDateAdded`, `LibraryScanner`, `LibraryService` view, `DiscoverService`, `RequestService`, `RequestViews`, `RequestSync*`, `ArrRequestSender`) on it. The scanner asks `IArrDateAdded` with the content kind; the check whether a service of that kind exists moves into the implementation.
  2. `IExternalServiceChangeParticipant` (rename of `IArrInstanceChangeParticipant`; change record with addon id, kind string and content kind) and both implementations; change detection in `ArrInstanceService` compares parsed settings values.
  3. Interim lock: the five lock callers of `RequestService` (create, approve, retry, send, cancel) take `JobLockKeys.RequestTitle` instead of the removed `ArrRequest` (today's title-wide serialization, so D146 (4) never weakens on the plan branch); `RequestTitleIds.LockKey` goes. T2 adds `request-send` and the protocol. Test seam: an internal `IRequestLockProbe` with two points (`AfterResolve`, before the locks; `BeforeInsert`, after the duplicate and season checks and before the insert or write; no-op singleton registered in `IntegrationsModule`) that tests replace through `TestHost` services, plus the `TestHost` option to register an `IJobLock` decorator that signals when an acquire waits. Tests asserting the old `arr-request:` prefix follow the interim key.
  4. Rewire every reader and writer mechanically: instance service and views keep their DTOs (`Kind` string <-> `ArrKind`, `Quality` <-> `Is4K`, settings JSON <-> fields); request views read overrides from `TargetSettings`; `ArrLibraryQueries` reads target profiles and 4K request profiles from JSON in memory; holdings read and write catalogue id rows; entry and quality keys parsed with `int.TryParse` (invariant), unparsable keys skipped, ids sorted numerically; pending actions with `ActionKind` <-> `ArrUnmonitorKind` and audit `Detail.kind` from `ArrUnmonitorKind`; YouTube states on `FeedEntryState` filtered by the source kind constant; user deletion table list `FeedEntryState`, `FeedFollow`. Shared test helpers (`ArrTestHost`, `ArrFakes`, `RequestRig`, `TestHost`) and every test that no longer compiles follow the new entities here; wave 4 tasks only use them.

### T1c: Migration, harness, migration tests and the existing tests
- Goal: migration `NeutralCoreTables` with its tests and the shared old-schema harness, the architecture scan, and every existing test green.
- Owns: every claimed file (serial chain).
- Depends on: T1b
- Verify: `tools/check-migrations.sh`; `NeutralCoreTablesMigrationTests` on both providers; the settings record unit tests; the architecture source scan of criterion 1; quick verify green.
- Brief:
  1. `tools/add-migration.sh NeutralCoreTables`, then edit both migrations. `Up`: create the new tables, `INSERT ... SELECT` every row with its id (Postgres `json_build_object(...)::text`, SQLite `json_object(...)`; booleans as JSON booleans, enum strings camelCase, nulls omitted; the parsed value must equal the record), holding catalogue id rows from `TmdbId` (`tmdb`) and `TvdbId` (`tvdb`), keys as decimal text, `TargetSettings` `NULL` when all three old columns are null, unique indexes after the copy. SQLite: after the new service and target tables are filled and before any `DropTable` of `ArrRequestTarget`/`ArrInstance`, rebuild `MediaRequest` by hand in one `Sql` step (`CREATE TABLE "ef_temp_MediaRequest"` with the new columns and FKs, `INSERT ... SELECT`, `DROP`, `RENAME`, recreate its indexes) so no `ON DELETE SET NULL` fires (`PRAGMA foreign_keys` is a no-op inside the migration transaction); remove the EF operations that would rebuild it again. `Down`: the guard first over every branch of scope 2 (Postgres `DO $$ ... RAISE EXCEPTION ... $$`, SQLite `CREATE TEMP TABLE` with `CHECK (n = 0)` filled by `INSERT ... SELECT COUNT(*)`, the `CatalogueIds` pattern), then the exact restore (PascalCase enums, `Is4K` from `Quality`, ints from text), with the SQLite `MediaRequest` rebuild after the old tables are restored and before the new ones are dropped.
  2. `tests/Snugshelf.IntegrationTests/Migrations/NeutralCoreTablesMigrationTests.cs`: seed and assertions of criterion 2 (JSON compared parsed with `JsonNode.DeepEquals` and as typed record, `TargetId`/`ServiceId`, the `Down` refusal table-driven per guard branch with row counts, on SQLite the `MediaRequest` table, FK and index definitions from `sqlite_master`/`pragma_foreign_key_list` compared with a freshly created database). The older upgrade tests that roll back across this migration assert the message of their own guard. Shared harness `NeutralCoreTablesHarness.cs`: seeds the old-schema rows of criteria 2 and 4 with known values (API key protected with the host's protector before the rollback), migrates, and starts a `TestHost` on that database for the view assertions of T2 and T3.
  3. Settings record unit tests in `tests/Snugshelf.Integrations.Tests/ArrSettingsTests.cs` (a non-ASCII root folder and an `&` round trip; parsed equality ignores key order and whitespace); `JobLockKeys` unit tests for both builders and ranks; `tests/Snugshelf.ArchitectureTests/NeutralCoreTablesTests.cs` (source scan of criterion 1 with a negative control).
  4. Run the quick level and the full `Snugshelf.IntegrationTests` by the T5 procedure (CI-style `postgres:18` on `docker-host` through `SNUGSHELF_TEST_PG`, container removed afterwards) and fix every test that breaks with the rename, incl. the older upgrade tests (old-schema SQL instead of removed entity types); behaviour tests of criteria 4 to 12 belong to wave 4. Report every changed file outside the claims.

### T2: Request locks, requests and holdings (behaviour and tests)
- Goal: the lock protocol of scope 6 and the request, holding and Discover behaviour of criteria 4 (request part), 7 and 8.
- Owns: `src/Snugshelf.Integrations/Requests/**`, `src/Snugshelf.Integrations/Sync/**`, `src/Snugshelf.Integrations/Arr/ArrRequestSender.cs`, `src/Snugshelf.Data/Requests/**`, `src/Snugshelf.Metadata/Discover/**`, `src/Snugshelf.Core/Data/JobLockKeys.cs`, `src/Snugshelf.Core/Requests/**`; tests `IntegrationTests/Requests/**` except `RequestRig.cs`, `IntegrationTests/Users/UserRequestRightsTests.cs`, `IntegrationTests/Arr/RequestSyncTests.cs`, `IntegrationTests/Arr/ArrLibrarySyncTests.cs`, `IntegrationTests/Arr/ArrRequestSenderTests.cs`, `IntegrationTests/Metadata/DiscoverTests.cs`, `IntegrationTests/Views/**` of the claims, new `IntegrationTests/Migrations/NeutralCoreTablesRequestViewTests.cs`, `Core.Tests/Requests/**`, `Data.Tests/JobLockKeysTests.cs`, `Integrations.Tests/RequestSyncRulesTests.cs`, `Integrations.Tests/ArrLibraryRowsTests.cs`.
- Depends on: T1c
- Verify: the named host tests on both providers; quick verify green.
- Brief: Switch create, approve, retry, send and cancel in `RequestService` from the interim title lock of T1b to the protocol of work package scope 6 (create: `media-request-user`, `request-title`, `request-send` together in rank order, re-resolve before the checks, start over on a different service, after 3 rounds 409 `item.conflict` with nothing written; approve: `request-title` only when the seasons change, service check before any write; send: only when the re-resolved service equals the locked one, otherwise the row stays `Approved`; cancel: send lock of the resolved service, none without a resolvable target; decline unchanged). Update the class doc comment of `RequestService`. Host tests of criterion 7 through both points of `IRequestLockProbe` (cross-service duplicate by two users with the advanced right, the first held at `BeforeInsert` until the lock decorator reports the second waiting, verified once to fail without `request-title`; retry to a re-resolved service; service switch; 409 after 3 rounds; send skip), the request part of criterion 4 through the T1c harness, and criterion 8 (sync rows and their rewrite, numeric key order, the D148 (4) 4K-request quality case, tvdb-only lookup, 24-hour cutoff).

### T3: Services, content kind and deletion through a media manager (behaviour and tests)
- Goal: criteria 4 (instance part), 5, 6, 9 and 10.
- Owns: `src/Snugshelf.Integrations/Arr/**` except `ArrRequestSender.cs`; `src/Snugshelf.Cleanup/**`; `src/Snugshelf.Data/Cleanup/**`; `src/Snugshelf.Data/Integrations/**`; `src/Snugshelf.Core/Integrations/**` except `ArrSettings.cs`; `src/Snugshelf.Core/Libraries/**`; `src/Snugshelf.Scanning/LibraryScanner.cs`; `src/Snugshelf.Server/Libraries/LibraryService.cs`; `src/Snugshelf.Server/Api/ArrEndpoints.cs`; tests `IntegrationTests/Arr/**` except `ArrTestHost.cs`, `ArrFakes.cs` and the three files of T2, `IntegrationTests/Cleanup/**`, `IntegrationTests/Libraries/LibraryTests.cs`, `IntegrationTests/Scanning/**` of the claims (incl. `ScanHarness.cs`, used only by T3's tests; the one harness a wave 4 task may change), `IntegrationTests/Benchmarks/ArrBulkBenchmark.cs`, new `IntegrationTests/Migrations/NeutralCoreTablesServiceViewTests.cs`, `Cleanup.Tests/**`, `Core.Tests/Integrations/**`, `Core.Tests/Kinds/**`, `Core.Tests/CleanupContractsTests.cs`, `LibraryTypes.Video.Tests/**`, `Integrations.Tests/ArrPathMapperTests.cs`, `Integrations.Tests/ArrWebhookPayloadTests.cs`, `Integrations.Tests/ArrScanDebouncerTests.cs`. The library sync participant (`Sync/ArrLibrarySync.cs`, owned by T2) is tested here for criterion 10; a needed code fix there is reported, not made.
- Depends on: T1c
- Verify: the named host and unit tests on both providers; `web-contract.json` unchanged; quick verify green.
- Brief: Host tests of criterion 4 (instance part through the T1c harness: view, `test` endpoint `ok: true`, webhook, rename keeps the armed rule and the holdings), criterion 5 (API writes rows with addon id and kind, default uniqueness per content kind and quality, delete refused with `arr.unmonitor_pending`), criterion 6 (content kind unit test for movies, shows, clips; coverage per content kind; `arrKind` of `GET /libraries/{id}`), criterion 9 (stored values on rule, run item and candidate, answered `deleteViaArr`, audit `Detail.action` `DeleteViaArr`, execution through the owning instance, pending action `unmonitor-episode` written and removed with audit `Detail.kind` `Episode`, `inArrMonitored` matching, vocabulary unchanged) and criterion 10 (DryRun move with `cleanup.rule.arr_changed`, holdings deleted, `arr.instance_busy`). Behaviour fixes only where a test shows a regression of the T1 chain.

### T4: Feeds and YouTube states (behaviour and tests)
- Goal: criteria 11 and 12.
- Owns: `src/Snugshelf.Integrations/YouTube/**`, `src/Snugshelf.Server/Api/YouTubeEndpoints.cs`, `src/Snugshelf.Server/Views/Enrichment/YouTubeEnrichers.cs`, `src/Snugshelf.Server/Views/Enrichment/ModelActions.cs`, `src/Snugshelf.Data/Export/SocialExportParts.cs`, `src/Snugshelf.Data/Users/SocialUserDeletionStep.cs`; tests `IntegrationTests/YouTube/**`, `IntegrationTests/Feeds/**`, `IntegrationTests/Import/Export/**`, `IntegrationTests/Users/**` except `UserRequestRightsTests.cs`, `IntegrationTests/Purge/SocialRowsTests.cs`, `Core.Tests/YouTube/**`, `Integrations.Tests/YouTube/**`.
- Depends on: T1c
- Verify: the named host tests on both providers; quick verify green.
- Brief: Host tests of criterion 11 (state write with source kind, read back, unlink keeps a seeded row of source kind `x.y`, housekeeping 181/179 days with an injected clock and a kept 181-day `x.y` row, export `states[]` with concrete values, user deletion of `FeedEntryState` and `FeedFollow`) and criterion 12 in `tests/Snugshelf.IntegrationTests/Feeds/FeedTablesTests.cs` (cascades from library, user and source; uniqueness of follows and entries, both providers).

### T5: Docs, full run and finish
- Goal: decision, domain docs, release test plan, CLAUDE.md upkeep, the full IntegrationTests run and the roadmap tick.
- Owns: `docs/features/REQUESTS.md`, `docs/features/DELETION_RULES.md`, `docs/features/VIEWS.md` (only where it names the replaced tables) and the shared files (`docs/OPEN_QUESTIONS.md`, `docs/ARCHITECTURE.md`, `docs/features/DATA_MODEL.md`, `docs/features/ADDONS.md`, `docs/release/TESTPLAN.md`, the CLAUDE.md files, `docs/README.md`, `docs/ROADMAP.md`).
- Depends on: T2, T3, T4
- Verify: every touched CLAUDE.md within its budget (`wc -c`); full `Snugshelf.IntegrationTests` by `dotnet test` green on a CI-style `postgres:18` on `docker-host` (`SNUGSHELF_TEST_PG`, `--shm-size 2g`, `max_connections=500`; the remote `DROP DATABASE` cleanup timeout of the PostgresFixture is judged separately) and on SQLite; quick verify green on the final tree.
- Brief: Runs in the main session. Before editing the shared docs, merge `main` into the plan branch so a parallel plan's edits are present; take the next free decision number. Record the decision (the eight decisions of the work package goal, the `Down` refusal, the lock protocol with its accepted window). DATA_MODEL rows of the replaced and new tables; ADDONS.md 2.2 (`ArrKind` rows, `DeleteViaArr` row, lock key row, `ArrLibraryEntry` in the catalogue id row) and 6.3 rows marked built with the as-built names; ARCHITECTURE.md lock catalogue rows 33 and 34; REQUESTS.md 61; DELETION_RULES where it names `ArrUnmonitorPending`; CLAUDE.md of Core, Data, Data/Cleanup, Cleanup (and its Actions, Rules, Runs files), Integrations, Integrations/Requests, Integrations/YouTube, Metadata/Discover, Scanning, Server/Users, Server/Views/Enrichment, `src/CLAUDE.md` (the deletion rule paragraph keeps `DeleteViaArr` as the API value), `tests/CLAUDE.md`. New TESTPLAN section: items per acceptance criterion and the mixed states image x database (old image refuses the newer schema, D50; new image backs up, then migrates; `Down` only by restore after going live) and external systems x new image (Sonarr/Radarr webhooks keep their URL because ids are kept; a pending unmonitor of the old image is processed and removed by the new one; an `Executing` `DeleteViaArr` candidate started on the old image resumes on the new one; API clients and the WebUI see no change), each with evidence or "not checkable". Run the full IntegrationTests as stated, tick the acceptance criteria and the roadmap task.

## Waves

- Wave 1: T1a (alone)
- Wave 2: T1b (alone, on the plan branch after T1a)
- Wave 3: T1c (alone, on the plan branch after T1b; T1a to T1c are one serial chain split for the size of one agent's context, the schema and contract change breaks every consumer)
- Wave 4: T2, T3, T4 (parallel; disjoint owned files; contracts, harness and test helpers fixed by the T1 chain; each in its own worktree forked from the plan branch, merged one after another with quick verify after each)
- Wave 5: T5 (main session)

## Tests to add

- `IntegrationTests/Migrations/NeutralCoreTablesMigrationTests` (both providers, `Up` values incl. `TargetId`/`ServiceId`, parsed JSON, `Down` restore, table-driven `Down` refusal) and the shared `NeutralCoreTablesHarness` (T1c).
- Settings record unit tests incl. non-ASCII and `&`, `JobLockKeys.RequestTitle`/`RequestSend` unit tests (T1c).
- Architecture source scan for the removed names with a negative control (T1c).
- Lock protocol (cross-service duplicate, service switch, 409 after 3 rounds, send skip), request views across the migration, holdings with catalogue id rows, their rewrite, numeric key order, the 4K-request quality case and the tvdb lookup (T2).
- Instance view, `test` endpoint and webhook across the migration, rename without DryRun, service and target writes, default uniqueness, content kind mapping and library `arrKind`, deletion through the manager with the pending action and audit details, `inArrMonitored` matching, service change participants (T3).
- YouTube state on `FeedEntryState`, unlink and housekeeping scoped to the source kind, export values, user deletion, feed table cascades and uniqueness (T4).

## Doc artifacts to update

- `docs/OPEN_QUESTIONS.md` (next free decision number); `docs/features/DATA_MODEL.md`; `docs/features/ADDONS.md` 2.2 and 6.3; `docs/ARCHITECTURE.md`; `docs/features/REQUESTS.md`; `docs/features/DELETION_RULES.md`; `docs/release/TESTPLAN.md` new section.
- No `openapi.json` or `schema.gen.ts` change (criterion 3).
- CLAUDE.md of the touched units (list in T5); `docs/README.md` only when a sub-file is added.
- `docs/ROADMAP.md`: tick "Neutral core tables".

## Verification steps

1. After each wave and each wave 4 merge: `plan-cli merge-check 2026-12-18-m8-neutral-core-tables` and `VERIFY_LEVEL=quick node .claude/verify.js` in the plan worktree (after T1a only the build of `Snugshelf.Core`, after T1b the solution build and the `openapi.json` comparison; quick verify from T1c on).
2. T5: full `Snugshelf.IntegrationTests` by `dotnet test` on a CI-style `postgres:18` on `docker-host` (`SNUGSHELF_TEST_PG`) and on SQLite; remove the container afterwards.
3. Final tree: green quick verify stamp, audit GREEN, then `plan-cli merge`. Qualified CI: no local full run through `verify.js`; after the developer's push ci-watch follows the origin/main pipeline, then the post-merge checks.
