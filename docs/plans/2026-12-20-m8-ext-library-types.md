---
title: "M8 wave 2: addon extension points, library types and views (contract 1.3.0)"
status: active
roadmap: "Addon extension points, library types and views (contract 1.3.0): library type (kinds with roles, path parser, item writer, settings validation, content kind, engine per leaf kind) with the library type list in the API and the WebUI, `IViewContributor` with route (`addon/<addonId>/...`) and slot registration replacing the pre-contract view seams, notification kinds with `INotificationPublisher`, addon translations with localized addon problem details, `IAddonAvailability` hooks for the library type rows of ADDONS.md section 9.2; core consumers go through the contract with today's code as built-in implementations; proven by fixture addons"
roadmap_reason: 
claims: [src/Snugshelf.Addons.Abstractions/**, src/Snugshelf.Server/Addons/**, src/Snugshelf.Server/Views/**, src/Snugshelf.Server/Localization/**, src/Snugshelf.Server/Libraries/**, src/Snugshelf.Server/Scanning/ScanRequests.cs, src/Snugshelf.Server/Api/JobEndpoints.cs, src/Snugshelf.Server/Api/LibraryScanEndpoints.cs, src/Snugshelf.Server/Api/LibraryEndpoints.cs, src/Snugshelf.Server/Api/NotificationEndpoints.cs, src/Snugshelf.Server/Http/LocalizedProblemDetails.cs, src/Snugshelf.Server/Users/SidebarOrderRules.cs, src/Snugshelf.Server/SnugshelfHost.cs, src/Snugshelf.Server/Startup/StartupSequence.cs, src/Snugshelf.Server/Startup/ExitCodes.cs, src/Snugshelf.Server/CLAUDE.md, src/Snugshelf.Core/Libraries/**, src/Snugshelf.Core/Items/Kinds/**, src/Snugshelf.Core/Notifications/**, src/Snugshelf.Core/Entities/Notifications.cs, src/Snugshelf.Core/Entities/User.cs, src/Snugshelf.Core/Cleanup/CleanupContracts.cs, src/Snugshelf.Core/LiveTv/LiveTvContracts.cs, src/Snugshelf.Core/CLAUDE.md, src/Snugshelf.Data/Notifications/**, src/Snugshelf.Data/Configurations/SocialConfigurations.cs, src/Snugshelf.Data/Configurations/AuthConfigurations.cs, src/Snugshelf.Data/Export/SocialExportParts.cs, src/Snugshelf.Data/LiveTv/ClipQueries.cs, src/Snugshelf.Data/Items/VisibleItems.cs, src/Snugshelf.Data.Postgres/Migrations/**, src/Snugshelf.Data.Sqlite/Migrations/**, src/Snugshelf.LibraryTypes.Video/**, src/Snugshelf.Scanning/**, src/Snugshelf.Metadata/Items/ItemService.cs, src/Snugshelf.Metadata/Items/CLAUDE.md, src/Snugshelf.Metadata/Refresh/MetadataRefresher.cs, src/Snugshelf.Metadata/Refresh/MetadataRefreshJob.cs, src/Snugshelf.Metadata/Home/RecentlyAddedHub.cs, src/Snugshelf.Streaming/Trickplay/TrickplayJobHandler.cs, src/Snugshelf.Streaming/LiveTv/Schedule/**, src/Snugshelf.Integrations/Arr/ArrLibraryFolders.cs, src/Snugshelf.Integrations/YouTube/YouTubeVideoDetails.cs, src/Snugshelf.Integrations/YouTube/YouTubeServices.cs, src/Snugshelf.Cleanup/Rules/**, src/Snugshelf.Cleanup/Runs/**, src/Snugshelf.Cleanup/CleanupModule.cs, src/Snugshelf.Cleanup/CLAUDE.md, src/CLAUDE.md, tests/Snugshelf.Addons.Fixtures.Library/**, tests/Snugshelf.Addons.Fixtures.Full/**, tests/Snugshelf.Addons.Abstractions.Tests/**, tests/Snugshelf.IntegrationTests/Snugshelf.IntegrationTests.csproj, tests/Snugshelf.IntegrationTests/packages.lock.json, tests/Snugshelf.IntegrationTests/Addons/**, tests/Snugshelf.IntegrationTests/Views/**, tests/Snugshelf.IntegrationTests/Libraries/**, tests/Snugshelf.IntegrationTests/Kinds/**, tests/Snugshelf.IntegrationTests/Notifications/**, tests/Snugshelf.IntegrationTests/LiveTv/ClipQueriesTests.cs, tests/Snugshelf.IntegrationTests/Database/TestHost.cs, tests/Snugshelf.IntegrationTests/Database/WiderAddonKeysTests.cs, tests/Snugshelf.IntegrationTests/Users/SidebarOrderTests.cs, tests/Snugshelf.Server.Tests/**, tests/Snugshelf.Core.Tests/Items/**, tests/Snugshelf.Metadata.Tests/MetadataSettingsTests.cs, tests/Snugshelf.LibraryTypes.Video.Tests/**, tests/Snugshelf.ArchitectureTests/**, tests/CLAUDE.md, web/e2e/**, web/tests/**, web/CLAUDE.md, docs/api/openapi.json, docs/api/breaking-allowed.txt, docs/features/ADDONS.md, docs/features/VIEWS.md, docs/features/DATA_MODEL.md, docs/OPEN_QUESTIONS.md, docs/ARCHITECTURE.md, docs/release/TESTPLAN.md, docs/README.md, CLAUDE.md, web/src/**, src/Snugshelf.Core/Cleanup/CleanupVocabulary.cs, src/Snugshelf.Server/packages.lock.json, tests/Snugshelf.Server.Tests/packages.lock.json, tests/Snugshelf.ArchitectureTests/packages.lock.json, tests/Snugshelf.LibraryTypes.Video.Tests/packages.lock.json, src/Snugshelf.Metadata/Refresh/CLAUDE.md, src/Snugshelf.Integrations/CLAUDE.md, src/Snugshelf.Core/Events/IClientEvent.cs, src/Snugshelf.Server/Events/EventVisibility.cs, src/Snugshelf.Server/Events/EventStreamEndpoints.cs, src/Snugshelf.Scanning/CLAUDE.md, docs/features/DELETION_RULES.md, docs/features/LIVE_TV.md, src/Snugshelf.Server/Api/UserEndpoints.cs, tests/Snugshelf.IntegrationTests/Cleanup/CleanupArrUpgradeStepTests.cs, tests/Snugshelf.Data.Tests/Notifications/NotificationRulesTests.cs, docs/DEPLOYMENT.md, src/Snugshelf.Integrations/YouTube/CLAUDE.md]
shared: [Snugshelf.slnx, docs/ROADMAP.md, Directory.Packages.props]
depends_on: []
migrations: true
---

# M8 wave 2: addon extension points, library types and views (contract 1.3.0)

Work package: [2026-12-20-m8-ext-library-types](../workpackages/2026-12-20-m8-ext-library-types.md)

## Linked roadmap task

<!-- generated by plan-cli from the frontmatter, do not edit -->
- Addon extension points, library types and views (contract 1.3.0): library type (kinds with roles, path parser, item writer, settings validation, content kind, engine per leaf kind) with the library type list in the API and the WebUI, `IViewContributor` with route (`addon/<addonId>/...`) and slot registration replacing the pre-contract view seams, notification kinds with `INotificationPublisher`, addon translations with localized addon problem details, `IAddonAvailability` hooks for the library type rows of ADDONS.md section 9.2; core consumers go through the contract with today's code as built-in implementations; proven by fixture addons

## Claimed files

<!-- generated by plan-cli from the frontmatter, do not edit -->
- `src/Snugshelf.Addons.Abstractions/**`
- `src/Snugshelf.Server/Addons/**`
- `src/Snugshelf.Server/Views/**`
- `src/Snugshelf.Server/Localization/**`
- `src/Snugshelf.Server/Libraries/**`
- `src/Snugshelf.Server/Scanning/ScanRequests.cs`
- `src/Snugshelf.Server/Api/JobEndpoints.cs`
- `src/Snugshelf.Server/Api/LibraryScanEndpoints.cs`
- `src/Snugshelf.Server/Api/LibraryEndpoints.cs`
- `src/Snugshelf.Server/Api/NotificationEndpoints.cs`
- `src/Snugshelf.Server/Http/LocalizedProblemDetails.cs`
- `src/Snugshelf.Server/Users/SidebarOrderRules.cs`
- `src/Snugshelf.Server/SnugshelfHost.cs`
- `src/Snugshelf.Server/Startup/StartupSequence.cs`
- `src/Snugshelf.Server/Startup/ExitCodes.cs`
- `src/Snugshelf.Server/CLAUDE.md`
- `src/Snugshelf.Core/Libraries/**`
- `src/Snugshelf.Core/Items/Kinds/**`
- `src/Snugshelf.Core/Notifications/**`
- `src/Snugshelf.Core/Entities/Notifications.cs`
- `src/Snugshelf.Core/Entities/User.cs`
- `src/Snugshelf.Core/Cleanup/CleanupContracts.cs`
- `src/Snugshelf.Core/LiveTv/LiveTvContracts.cs`
- `src/Snugshelf.Core/CLAUDE.md`
- `src/Snugshelf.Data/Notifications/**`
- `src/Snugshelf.Data/Configurations/SocialConfigurations.cs`
- `src/Snugshelf.Data/Configurations/AuthConfigurations.cs`
- `src/Snugshelf.Data/Export/SocialExportParts.cs`
- `src/Snugshelf.Data/LiveTv/ClipQueries.cs`
- `src/Snugshelf.Data/Items/VisibleItems.cs`
- `src/Snugshelf.Data.Postgres/Migrations/**`
- `src/Snugshelf.Data.Sqlite/Migrations/**`
- `src/Snugshelf.LibraryTypes.Video/**`
- `src/Snugshelf.Scanning/**`
- `src/Snugshelf.Metadata/Items/ItemService.cs`
- `src/Snugshelf.Metadata/Items/CLAUDE.md`
- `src/Snugshelf.Metadata/Refresh/MetadataRefresher.cs`
- `src/Snugshelf.Metadata/Refresh/MetadataRefreshJob.cs`
- `src/Snugshelf.Metadata/Home/RecentlyAddedHub.cs`
- `src/Snugshelf.Streaming/Trickplay/TrickplayJobHandler.cs`
- `src/Snugshelf.Streaming/LiveTv/Schedule/**`
- `src/Snugshelf.Integrations/Arr/ArrLibraryFolders.cs`
- `src/Snugshelf.Integrations/YouTube/YouTubeVideoDetails.cs`
- `src/Snugshelf.Integrations/YouTube/YouTubeServices.cs`
- `src/Snugshelf.Cleanup/Rules/**`
- `src/Snugshelf.Cleanup/Runs/**`
- `src/Snugshelf.Cleanup/CleanupModule.cs`
- `src/Snugshelf.Cleanup/CLAUDE.md`
- `src/CLAUDE.md`
- `tests/Snugshelf.Addons.Fixtures.Library/**`
- `tests/Snugshelf.Addons.Fixtures.Full/**`
- `tests/Snugshelf.Addons.Abstractions.Tests/**`
- `tests/Snugshelf.IntegrationTests/Snugshelf.IntegrationTests.csproj`
- `tests/Snugshelf.IntegrationTests/packages.lock.json`
- `tests/Snugshelf.IntegrationTests/Addons/**`
- `tests/Snugshelf.IntegrationTests/Views/**`
- `tests/Snugshelf.IntegrationTests/Libraries/**`
- `tests/Snugshelf.IntegrationTests/Kinds/**`
- `tests/Snugshelf.IntegrationTests/Notifications/**`
- `tests/Snugshelf.IntegrationTests/LiveTv/ClipQueriesTests.cs`
- `tests/Snugshelf.IntegrationTests/Database/TestHost.cs`
- `tests/Snugshelf.IntegrationTests/Database/WiderAddonKeysTests.cs`
- `tests/Snugshelf.IntegrationTests/Users/SidebarOrderTests.cs`
- `tests/Snugshelf.Server.Tests/**`
- `tests/Snugshelf.Core.Tests/Items/**`
- `tests/Snugshelf.Metadata.Tests/MetadataSettingsTests.cs`
- `tests/Snugshelf.LibraryTypes.Video.Tests/**`
- `tests/Snugshelf.ArchitectureTests/**`
- `tests/CLAUDE.md`
- `web/e2e/**`
- `web/tests/**`
- `web/CLAUDE.md`
- `docs/api/openapi.json`
- `docs/api/breaking-allowed.txt`
- `docs/features/ADDONS.md`
- `docs/features/VIEWS.md`
- `docs/features/DATA_MODEL.md`
- `docs/OPEN_QUESTIONS.md`
- `docs/ARCHITECTURE.md`
- `docs/release/TESTPLAN.md`
- `docs/README.md`
- `CLAUDE.md`
- `web/src/**`
- `src/Snugshelf.Core/Cleanup/CleanupVocabulary.cs`
- `src/Snugshelf.Server/packages.lock.json`
- `tests/Snugshelf.Server.Tests/packages.lock.json`
- `tests/Snugshelf.ArchitectureTests/packages.lock.json`
- `tests/Snugshelf.LibraryTypes.Video.Tests/packages.lock.json`
- `src/Snugshelf.Metadata/Refresh/CLAUDE.md`
- `src/Snugshelf.Integrations/CLAUDE.md`
- `src/Snugshelf.Core/Events/IClientEvent.cs`
- `src/Snugshelf.Server/Events/EventVisibility.cs`
- `src/Snugshelf.Server/Events/EventStreamEndpoints.cs`
- `src/Snugshelf.Scanning/CLAUDE.md`
- `docs/features/DELETION_RULES.md`
- `docs/features/LIVE_TV.md`
- `src/Snugshelf.Server/Api/UserEndpoints.cs`
- `tests/Snugshelf.IntegrationTests/Cleanup/CleanupArrUpgradeStepTests.cs`
- `tests/Snugshelf.Data.Tests/Notifications/NotificationRulesTests.cs`
- `docs/DEPLOYMENT.md`
- `src/Snugshelf.Integrations/YouTube/CLAUDE.md`

Shared (bottleneck) files, change sparingly:
- `Snugshelf.slnx`
- `docs/ROADMAP.md`
- `Directory.Packages.props`

Changes migrations: only one claimed plan with migrations at a time.

## Tasks

Rules for every task agent: follow the repo `CLAUDE.md` and the unit `CLAUDE.md` files of what you touch (read
`src/CLAUDE.md` first, including "Change types"); stay inside the owned files; English in files, no comments except a
short WHY; both database providers; no raw SQL; tests check concrete values; working commits allowed, never touch
`main`, never push; build and test parallelism at most (80 % of cores) / (agents in the wave); Docker only through the
`docker-host` context; single IntegrationTests classes with `SNUGSHELF_TEST_PG` against a `postgres:18` container on
the Docker host (`--shm-size 2g`, `max_connections=500`), removed afterwards; never grep after `cd`, use absolute
paths; end with your own `VERIFY_LEVEL=quick node .claude/verify.js`; stop every background shell you started before
the final report. The binding texts are the work package of this plan (decisions 1 to 10, scope 1 to 11),
`docs/features/ADDONS.md` and `docs/features/VIEWS.md`. Existing tests that need only mechanical changes (a
constructor that now takes the registry) may be edited by the task that owns the changed production type.

Bottleneck note (D161 (6) pattern, recorded in D168): `SnugshelfHost.cs` (remove the early `IItemKinds` resolution and
the enum transformer, map `listLibraryTypes`) and `Startup/StartupSequence.cs` (one freeze call after step 8a) are
changed by T2 only; no other open plan claims them.

### T0: Golden views (main session, before wave 2)
- Goal: a committed regression guard for every built-in view document before T2 and T3 change what they read.
- Owns: new `tests/Snugshelf.IntegrationTests/Views/Golden/**`.
- Depends on: T1 (runs on the plan branch after the wave 1 merge).
- Verify: the golden test passes on SQLite and Postgres against the unchanged built-in views.
- Brief: a host test that builds every built-in route the existing view tests cover (fixed seed data, fixed clock and
  ids) for all four `ViewTestKit` catalogues (Primitive, Full, Apple, Tv) and compares the serialized resolved
  documents with committed JSON fixtures (`SNUGSHELF_UPDATE_FIXTURES=1` writes them). T2 and T3 keep it green; only the
  main session changes a fixture, at a merge, with the reason from the task report.

### T1: Contract 1.3.0, loader, translations, named endpoints and the fixture addon
- Goal: the contract of scope 1 exists, the loader validates and stages it (scope 2), translations load and format,
  addon endpoints can be named, and `Fixtures.Library` registers one contribution of each new kind.
- Owns: `src/Snugshelf.Addons.Abstractions/**`, `src/Snugshelf.Server/Addons/Loading/**`,
  `src/Snugshelf.Server/Addons/Hosting/AddonBuilder.cs`, `.../Hosting/AddonContributions.cs`,
  `.../Hosting/AddonContributionValidator.cs`, `.../Hosting/LoadedAddon.cs`, new `.../Hosting/AddonTexts.cs`,
  `src/Snugshelf.Server/Addons/Http/AddonEndpointDataSource.cs`, `src/Snugshelf.Server/Addons/OpenApi/**`,
  `src/Snugshelf.Server/Addons/Registries/AddonRegistry.cs`, new
  `src/Snugshelf.Server/Addons/Registries/BuiltInContributionNames.cs`, `src/Snugshelf.Server/Addons/CLAUDE.md`,
  `src/Snugshelf.Addons.Abstractions/CLAUDE.md`, `tests/Snugshelf.Addons.Fixtures.Library/**`,
  `tests/Snugshelf.Addons.Fixtures.Full/**`, `tests/Snugshelf.Addons.Abstractions.Tests/**`,
  `tests/Snugshelf.IntegrationTests/Snugshelf.IntegrationTests.csproj`, `tests/Snugshelf.IntegrationTests/packages.lock.json`,
  `tests/Snugshelf.IntegrationTests/Addons/AddonFixtures.cs`, `.../Addons/LoaderContributionTests.cs`,
  `.../Addons/EndpointTests.cs`, new `.../Addons/LibraryFixtureLoadTests.cs`, `Snugshelf.slnx`.
- Depends on: none.
- Verify: `dotnet test --project tests/Snugshelf.Addons.Abstractions.Tests`; IntegrationTests classes
  `LoaderContributionTests`, `LibraryFixtureLoadTests`, `LoadContextTests`, `EndpointTests` on SQLite and Postgres;
  quick verify.
- Brief: Read `src/Snugshelf.Addons.Abstractions/CLAUDE.md`, `src/Snugshelf.Server/Addons/CLAUDE.md`, ADDONS.md 2.1,
  3, 4.1, 4.2, 5, 10 and the work package.
  (1) Namespaces `LibraryTypes`, `ViewContributions`, `Notifications`, `Texts` (do not change the `Views` document
  model). `LibraryTypes`: `ILibraryType` (`Name`, `Kinds`, `HasFolders`, `HasItems`, `ParsePath(string)` ->
  `ParsedPath?`, `LibrarySettingsImpact(JsonObject?, JsonObject?)`, `ItemSettingsImpact(...)`,
  `ValidateLibrarySettings(JsonObject)`, `ValidateItemSettings(string kind, JsonObject)` -> `SettingsProblem?` (local
  code, field)), `KindDescriptor(Name, KindRole, KindFlags, KindContent?, Engine?)`, `ParsedPath(Levels, AnchorKey,
  VersionName, PartNumber, StackKey)`, `ParsedLevel(Kind, Title, Year, IndexNumber, IndexNumberEnd,
  ParentIndexNumber, ExternalIds, Extra)`, `SettingsImpact` (`None`, `Rematch`, `RefreshThenRematch`). Names
  `^[a-z0-9][a-z0-9-]{0,31}$` for kinds and library types; engines from `video-player`, `audio-player`,
  `page-reader`, `epub-reader`, `youtube-embed`; engine required for playable roles, refused for containers.
  `ViewContributions`: `IViewContributor` (`BuildAsync(AddonViewRequest)` -> `ViewDocument?`,
  `BuildSectionAsync(...)` -> `ViewSection?`), `AddonViewRequest` per scope 1, `ViewSlots` constants. Builder:
  `AddLibraryType<T>(name)`, `AddViewRoute<T>(pattern)` (relative to `addon/<addonId>/`), `AddItemView<T>(params
  string[] kinds)`, `AddLibraryView<T>(libraryType)`, `AddLibraryTab<T>(libraryType, key)`, `AddSlotSection<T>(slot,
  name)`, `AddNavigationEntry<T>(key)`, `AddSettingsTab<T>(key)`, `AddNotificationKind<T>(name)`.
  `Notifications`: `IAddonNotificationDetails` (resolve title, string details and the line per row for a language;
  rows already filtered by visibility), `AddonNotificationDraft` (user, local kind, dedupe key, payload, item,
  library or catalogue target), `IAddonNotifications.PublishAsync`. `Texts`: `IAddonTexts.Format(language, key,
  arguments)`. Endpoints: `MapGet`/`MapPost`/`MapPut`/`MapDelete` gain an optional `name` (local name rule); a named
  endpoint gets `EndpointNameMetadata` `<addonId>:<name>` in `AddonEndpointDataSource` and the `operationId` in the
  addon's OpenAPI. `ContractInfo.Version` and the assembly version 1.3.0.
  (2) Loader: staging and the checks of scope 2. `BuiltInContributionNames` reads the live built-in sources through
  DI (`IBuiltInLibraryTypes`, `IBuiltInViewKeys`: interfaces defined here with empty default registrations; T2 and T3
  register the real sources). Role chain check: the kinds of one type must allow at least one valid chain
  (`standalone`, or `series` + `series-group` + `series-entry`). Manifest keys `libraryTypes`, `routes`, `slots`
  (`"<slot>:<name>"`), `navigation`, `settingsTabs`, `notificationKinds`, `engines` checked.
  (3) Translations: `translations/<lang>.json` from the addon folder (flat object of ICU strings compiled with the
  server's `MessageFormat` package; an invalid file refuses the addon); `IAddonTexts` resolvable from the addon's
  provider, fallback `en`, then the key; a library type needs `libraryTypes.<name>` in `en`.
  (4) `Fixtures.Library` per WP scope 10 (project like `Fixtures.Full`, `AddonFixture="Library"` reference in the
  IntegrationTests project, contract `>=1.3 <2`); parser `<Series>/<Volume NN>/<NN> <Title>.pdf` -> series, volume,
  book; `<Title>.pdf` -> booklet; `<Series>/<NN> <Title>.pdf` (no volume) -> a level chain the adapter must refuse
  (test material for T2); library setting `shelfColor` (string, max 20, problem `shelf_color_invalid`); item views
  for `book` and `booklet`, library view with tab `authors`, route `stats`, one section per slot, navigation entry
  `stats`, settings tab `books`, notification kind `new-book` with endpoint `POST books/notify` (named), a named `GET
  books/{id}/details` used as section source, translations de/en for every text and `problems.shelf_full`, an
  endpoint answering that problem without `detail`, one section that is admin-only via `AdminView`, Humanizer.Core
  2.14.1 used in the `stats` route.
  (5) Tests: abstractions round trips and refusals; the loader refusals of the acceptance criterion that do not need
  the T2/T3 sources (with a test registration of built-in names); translation fallback; named endpoint operation id
  in the addon OpenAPI; `Fixtures.Library` next to `Fixtures.Old` both answering. Update both CLAUDE.md files.

### T2: Library type registry, built-ins on the contract, 9.2 rows, `listLibraryTypes`
- Goal: one registry over contract library types (built-in video types and addons through one adapter), frozen
  before step 9; libraries of unavailable types follow ADDONS.md 9.2; the type list and the open `ItemKind` are in
  the API.
- Owns: `src/Snugshelf.Core/Libraries/**`, `src/Snugshelf.Core/Items/Kinds/**`, `src/Snugshelf.Core/CLAUDE.md`,
  `src/Snugshelf.LibraryTypes.Video/**`, `src/Snugshelf.Scanning/**` (scanner, triggers, scan job),
  `src/Snugshelf.Metadata/Items/ItemService.cs`, `src/Snugshelf.Metadata/Items/CLAUDE.md`,
  `src/Snugshelf.Metadata/Refresh/MetadataRefresher.cs`, `src/Snugshelf.Metadata/Refresh/MetadataRefreshJob.cs`,
  `src/Snugshelf.Metadata/Home/RecentlyAddedHub.cs`, `src/Snugshelf.Streaming/Trickplay/TrickplayJobHandler.cs`,
  `src/Snugshelf.Streaming/LiveTv/Schedule/**`, `src/Snugshelf.Data/LiveTv/ClipQueries.cs`,
  `src/Snugshelf.Data/Items/VisibleItems.cs`, `src/Snugshelf.Integrations/Arr/ArrLibraryFolders.cs`,
  `src/Snugshelf.Cleanup/Rules/**`, `src/Snugshelf.Cleanup/Runs/**`, `src/Snugshelf.Cleanup/CleanupModule.cs`,
  `src/Snugshelf.Cleanup/CLAUDE.md`, `src/Snugshelf.Core/Cleanup/CleanupVocabulary.cs` (DryRun reason),
  `src/Snugshelf.Core/LiveTv/LiveTvContracts.cs` (notice code), `src/Snugshelf.Server/Libraries/**`, `src/Snugshelf.Server/Scanning/ScanRequests.cs`,
  `src/Snugshelf.Server/Api/JobEndpoints.cs`, `src/Snugshelf.Server/Api/LibraryScanEndpoints.cs`,
  `src/Snugshelf.Server/Api/LibraryEndpoints.cs`, `src/Snugshelf.Server/SnugshelfHost.cs`,
  `src/Snugshelf.Server/Startup/StartupSequence.cs`, `src/Snugshelf.Server/Startup/ExitCodes.cs`,
  `src/Snugshelf.Server/packages.lock.json` and every other `packages.lock.json` the new project reference changes
  (`tests/Snugshelf.Server.Tests`, `tests/Snugshelf.IntegrationTests` handed over from T1,
  `tests/Snugshelf.ArchitectureTests`, `tests/Snugshelf.LibraryTypes.Video.Tests`),
  `src/Snugshelf.Metadata/Refresh/CLAUDE.md`, `src/Snugshelf.Integrations/CLAUDE.md`, new
  `src/Snugshelf.Server/Addons/Registries/ContractLibraryTypes.cs`, `src/Snugshelf.Server/Addons/Hosting/AddonFailureGuard.cs`,
  `src/Snugshelf.Server/Addons/Hosting/AddonHostServices.Registration.cs`, new
  `src/Snugshelf.Server/Localization/TextKeys.LibraryTypes.cs`, new
  `src/Snugshelf.Server/Localization/Texts/{de,en}/library-types.json`, `docs/api/breaking-allowed.txt`,
  `docs/api/openapi.json`, `web/src/api/schema.gen.ts`, `tests/Snugshelf.Core.Tests/Items/**`,
  `tests/Snugshelf.LibraryTypes.Video.Tests/**`, `tests/Snugshelf.Metadata.Tests/MetadataSettingsTests.cs`,
  `tests/Snugshelf.IntegrationTests/Libraries/**`, `tests/Snugshelf.IntegrationTests/Kinds/**`,
  `tests/Snugshelf.IntegrationTests/LiveTv/ClipQueriesTests.cs`, `tests/Snugshelf.IntegrationTests/Database/TestHost.cs`,
  new `tests/Snugshelf.IntegrationTests/Addons/LibraryTypeTests.cs`, new `.../Addons/LibraryTypeUnavailableTests.cs`,
  `tests/Snugshelf.ArchitectureTests/**`, `tests/Snugshelf.Server.Tests/Views/Enrichment/EnrichmentRig.cs`.
- Depends on: T1.
- Verify: unit tests of Core, LibraryTypes.Video and Metadata; IntegrationTests classes `LibraryTypeTests`,
  `LibraryTypeUnavailableTests`, `Kinds/*`, `Libraries/*`, `Scanning/*`, `Cleanup/*`, `LiveTv/*` on SQLite and
  Postgres; architecture tests; `CI_COMMIT_BEFORE_SHA=3ca565d7 node tools/ci/openapi-breaking.mjs parent` with oasdiff
  1.43.0 installed in a scratch folder (no repo change); the golden views of T0 unchanged; quick verify.
- Brief: Read `src/Snugshelf.Core/CLAUDE.md`, D165 and D167 in `docs/OPEN_QUESTIONS.md`, ADDONS.md 2.2, 3, 9.2 and
  the work package.
  (1) Built-ins on the contract: `Snugshelf.LibraryTypes.Video` references `Snugshelf.Addons.Abstractions` (update the
  layering rule in `tests/Snugshelf.ArchitectureTests/Layering.cs`); movies, shows, clips and youtube implement
  `ILibraryType` with today's behaviour (anime and clip settings validation move into the types; their tests keep
  their expected values); they register as built-in contract types (no addon id).
  (2) `ContractLibraryTypes` adapts every contract `ILibraryType` (built-in and addon) to the core
  `ILibraryTypeHandler`; addon calls run guarded (a synchronous guard variant in `AddonFailureGuard`: an exception of
  `ParsePath` makes that file a scan error with the addon id, at most one notice per addon and hour; a parse result
  breaking decision 8 is a scan error too). A core registry `ILibraryTypeRegistry` (lookup, all types: built-ins in
  today's order then addons by id, `IsRegistered`) is frozen by one call in `StartupSequence` right after step 8a;
  `IItemKinds` becomes a facade over the frozen registry whose members throw `InvalidOperationException` before the
  freeze; a built-in descriptor conflict ends the start with a new exit code `LibraryTypesInvalid`; the freeze runs in
  a `finally` after `LoadAsync` (a loader crash still freezes the built-ins). Consumers read the registry on use, never
  in a constructor (`ArrDependentRules`, `ArrLibraryFolders` build their content kind map lazily); a test resolves
  every singleton consumer before the freeze without exception. Remove the
  `IItemKinds` resolution in `UseSnugshelf`. Replace every `IEnumerable<ILibraryTypeHandler>` consumer and
  `LibraryContentKinds.Map` with the registry; `ItemKindDescriptor` gains `Engine` (video `video-player` for movie
  and episode, clip `video-player`, part of descriptor equality). Register the real `IBuiltInLibraryTypes` source of
  T1. The scanner, refresh and trickplay paths go through the registry.
  (3) 9.2 rows per WP scope 4: unavailable = type not registered at this start. Non-admin viewers drop such libraries
  from `ItemViewer.LibraryIds` where the viewer is built (`VisibleItems`/`ItemService.ViewerAsync`), so every list
  follows; `LibraryView.typeAvailable`; manual triggers 409 `library.type_unavailable`; `ScanTriggerService` skips
  such libraries; `scan`, `metadata-refresh` and `trickplay` handlers succeed with counter `typeUnavailable`; a
  cleanup start-up step `cleanup-library-type` in slot 12 (registered in `CleanupModule`) moves every armed rule that
  touches at least one such library to DryRun with reason `CleanupDryRunReasons.LibraryTypeUnavailable` and notice
  `cleanup.rule.library_type_unavailable` (pattern `ArrOwnershipUpgradeStep`, `CleanupRuleTransitions.ToDryRunAsync`);
  a Live TV start-up step `livetv-fillers` in slot 12 (registered in the Live TV schedule module under
  `src/Snugshelf.Streaming/LiveTv/Schedule/`) raises
  `livetv.fillers_unavailable` (scope = channel id) for channels whose filler sources are only such libraries; the
  scheduler skips those fillers. The test library types in `tests/Snugshelf.IntegrationTests/Kinds/` get engines for
  their playable kinds. New codes go through the change type "New server code the WebUI shows" except the
  web texts (T5): contract classes, `WebContractTests` gains `LiveTv.Notices` and the libraries code,
  `SNUGSHELF_UPDATE_FIXTURES=1 dotnet test --project tests/Snugshelf.ArchitectureTests`. Restore and commit every
  changed `packages.lock.json`.
  (4) `GET /api/v1/library-types` (`listLibraryTypes`, policy `api`): `{ types: [{ name, addonId, label, hasFolders,
  hasItems, listed, fillerCapable, series, contentKind, kinds: [{ name, role, flags, contentKind, engine }] }] }`;
  labels from `library-types.json` for built-ins and the addon's `libraryTypes.<name>`.
  (5) OpenAPI: `ItemKind` `type: string` with a static description naming the first-party kinds (no registry access
  in document generation); add the oasdiff lines to `docs/api/breaking-allowed.txt` with reason "D168 (6)";
  regenerate `openapi.json` (Debug build) and `schema.gen.ts` (`npm run api:generate`).
  (6) Architecture: source scans for `IEnumerable<ILibraryTypeHandler>` outside the registry and adapter and for
  `NotificationKinds.All` outside T4's registry, each with a negative control (T4 removes the uses in wave 2; the scan
  for `NotificationKinds.All` ships skipped and the main session enables it after the wave 2 merge). (7) Tests per the acceptance criteria on the registry freeze, `Fixtures.Library` scan, the
  refusals that need built-in names, every 9.2 row and `listLibraryTypes` (non-admin included).

### T4: Notification kinds, wider keys migration and localized addon problems
- Goal: notification kinds come from a registry of core and addon kinds, addon keys fit the stored columns, and addon
  problems carry translated `detail`.
- Owns: `src/Snugshelf.Core/Notifications/**`, `src/Snugshelf.Core/Entities/Notifications.cs`,
  `src/Snugshelf.Core/Entities/User.cs`, `src/Snugshelf.Data/Notifications/**`,
  `src/Snugshelf.Data/Configurations/SocialConfigurations.cs`, `src/Snugshelf.Data/Configurations/AuthConfigurations.cs`,
  `src/Snugshelf.Data/Export/SocialExportParts.cs`, `src/Snugshelf.Data.Postgres/Migrations/**`,
  `src/Snugshelf.Data.Sqlite/Migrations/**`, `src/Snugshelf.Server/Users/SidebarOrderRules.cs`,
  `src/Snugshelf.Server/Api/NotificationEndpoints.cs`, `src/Snugshelf.Server/Localization/**` (except T2's new
  files), `src/Snugshelf.Server/Http/LocalizedProblemDetails.cs`, new
  `src/Snugshelf.Server/Addons/Registries/AddonNotificationKinds.cs`, new
  `src/Snugshelf.Server/Addons/Hosting/AddonNotifications.cs`, new
  `src/Snugshelf.Server/Addons/Hosting/AddonHostServices.Notifications.cs`, new
  `src/Snugshelf.Server/Addons/Http/AddonProblemTexts.cs`, `src/Snugshelf.Integrations/YouTube/YouTubeVideoDetails.cs`,
  `src/Snugshelf.Integrations/YouTube/YouTubeServices.cs`, `tests/Snugshelf.IntegrationTests/Notifications/**`,
  `tests/Snugshelf.IntegrationTests/Users/SidebarOrderTests.cs`, `src/Snugshelf.Server/Api/UserEndpoints.cs` (the
  sidebar key length in the operation description), new
  `tests/Snugshelf.IntegrationTests/Addons/AddonNotificationTests.cs`, new `.../Addons/AddonProblemTextTests.cs`, new
  `.../Database/WiderAddonKeysTests.cs`, `tests/Snugshelf.Server.Tests/Localization/**`,
  `src/Snugshelf.Data/Notifications/CLAUDE.md`.
- Depends on: T1.
- Verify: IntegrationTests classes `Notifications/*`, `AddonNotificationTests`, `AddonProblemTextTests`,
  `WiderAddonKeysTests`, `SidebarOrderTests` on SQLite and Postgres; migrations check of `verify.js`; quick verify.
- Brief: Read ADDONS.md 3 and 5.5, VIEWS.md 9.2 and 9.3, `docs/features/DATA_MODEL.md` (notifications, users) and the
  work package.
  (1) Migration `WiderAddonKeys` with `tools/add-migration.sh WiderAddonKeys` (never `dotnet ef` for one provider):
  `UserNotification.Kind` 200, `User.NotificationPrefs` without a length limit (text; `User.SidebarOrder` has none
  already), `SidebarOrderRules.MaxKeyLength` 200; `Down` refuses when a row would not fit the old lengths.
  (2) A core registry `INotificationKinds` (core kinds in today's order including `youtube-video` as the built-in kind
  of the YouTube code, then addon kinds `<addonId>:<name>` by addon id and registration order) replaces
  `NotificationKinds.All` in the publisher (an unregistered kind throws `InvalidOperationException`), the list and
  unread count (rows of unregistered kinds left out), the detail lookup, the prefs (`NotificationPrefsJson` keeps
  stored kinds it does not know unchanged on read and write; `setOwnNotificationPrefs` validates against the registry
  and merges with the stored unknown kinds) and `SocialExportParts` (stored kinds as they are). The addon adapter maps
  `IAddonNotificationDetails` to `INotificationDetailSource` inside `AddonFailureGuard` (a failure lists the rows
  without details); targets are filtered by the viewer like core kinds before details run. The raw list gains `text`
  (the localized line, one formatter shared with `labels.text`); `getOwnNotificationPrefs` gains `kinds: [{ kind,
  label, on }]`. Expose kind, label and line to the views (T3 reads them). `AddAddonNotificationKinds()` in the new
  `AddonHostServices.Notifications.cs`; the main session adds its call to `AddonHostServices.Registration.cs` at the
  merge.
  Also the notification part of the 9.2 test row (with `Fixtures.Library` disabled its notifications are not listed or
  counted, a core pref change keeps the addon kind off, both are back after enabling).
  (3) Addon problems: `AddonProblemTexts` fills a missing `detail` from the addon's `problems.<code>` in the request
  language, else `en`; without one `detail` stays absent (`title` = reason phrase, as today).
  (4) Regenerate `openapi.json` and `schema.gen.ts` locally for its own check but do not commit them (T2 owns them in
  this wave; the main session regenerates once after the wave). (5) Tests per the acceptance criteria on notifications, problems and the
  migration (100-character addon id plus 64-character name; 172-character sidebar key; prefs with twenty such kinds).

### T3: Views through `IViewContributor`
- Goal: one contract dispatch for item, library, route, slot, navigation and settings tab contributions, built-in and
  addon; addon content is guarded, limited in time and follows availability.
- Owns: `src/Snugshelf.Server/Views/**`, new `src/Snugshelf.Server/Addons/Registries/ContractViews.cs`,
  `src/Snugshelf.Server/Addons/Api/AddonAdminService.cs` (client event on `setAddonEnabled`),
  `src/Snugshelf.Server/Addons/Registries/AddonAvailability.cs` (per-request snapshot),
  `src/Snugshelf.Core/Events/IClientEvent.cs`, `src/Snugshelf.Server/Events/EventVisibility.cs`,
  `src/Snugshelf.Server/Events/EventStreamEndpoints.cs`, `tests/Snugshelf.Server.Tests/EventFormatTests.cs`,
  `docs/api/openapi.json` and `web/src/api/schema.gen.ts` (the event description, wave 3),
  `src/Snugshelf.Server/Addons/Hosting/AddonHostServices.Registration.cs` (its registration line, after the wave 2
  merge), `src/Snugshelf.Server/Addons/Hosting/AddonFailureGuard.cs` (timeout variant, after the wave 2 merge),
  `tests/Snugshelf.IntegrationTests/Views/**`, `tests/Snugshelf.Server.Tests/Views/**`, new
  `tests/Snugshelf.IntegrationTests/Addons/AddonViewTests.cs`, `src/Snugshelf.Server/Views/CLAUDE.md`.
- Depends on: T2, T4.
- Verify: every IntegrationTests class under `Views/` and `AddonViewTests` on SQLite and Postgres, Server.Tests views,
  quick verify.
- Brief: Read `src/Snugshelf.Server/Views/CLAUDE.md`, VIEWS.md 6.4, 8, 9.2, 10, ADDONS.md 5.1 to 5.3 and the work
  package. (0) The golden views of T0 stay green; the dispatch passes built-in documents and sections through without
  copying (host annotations such as `StoreHidden` and `AdminOnly` are kept by object identity, `ViewAnnotations`).
  (1) Remove `IItemViewBuilder`/`ILibraryViewBuilder`; `ContractViews` holds every view contribution (built-in and
  addon) and the engine dispatches `item/{id}` by the item's kind, `library/{id}` and its sub-routes by the library's
  type, else the core defaults (also for a type whose addon is no longer available, decision 5). The video, shelf and
  YouTube builders implement `IViewContributor` and register as built-in contributions; the YouTube settings tab is a
  built-in settings tab. The core default item view takes the play engine from the kind descriptor. Register the real
  `IBuiltInViewKeys` source of T1 (route shapes, navigation keys, settings tab keys).
  (2) Routes `addon/<addonId>/...`, library tabs `library/{id}/addon/<addonId>/<key>`, settings tabs route
  `addon/<addonId>/settings/<key>` with key `addon:<addonId>:<key>` in the tab switcher, navigation entries
  `addon:<addonId>:<key>` ordered by `User.SidebarOrder` (VIEWS.md 8.1); slot sections at their slots, core first,
  then by addon id and registration order, section ids `<addonId>:<name>`.
  (3) URL guard: `ApiOperationIndex` also indexes named addon endpoints; the dispatch passes the owner to the guard
  (`Apply(document, ownerAddonId)` for addon routes and addon item and library views, per slot section the
  contributing addon); an operation id `<addonId>:<name>` is accepted only when its prefix equals the owner and the
  owner is in the request's availability snapshot; host content (owner `null`) never accepts addon operations; `ViewTestKit` reads `GET /api/v1/addons/<id>/openapi.json`
  of loaded addons and skips `SchemaCheck` for addon models.
  (4) `AddonViewRequest.AdminView` = admin user and catalogue `admin: true`; the item and library JSON are the
  `getItem`/`getLibrary` answers the host already loaded for this viewer.
  (5) One `IAddonAvailability` snapshot per view request; every addon contribution call inside the guard with 5 s;
  a failing or late slot section is left out, a failing route answers 500 `server.internal_error` with the addon id in
  `detail`. New client event type `addons-changed` (every signed-in user, payload the addon id) published by
  `setAddonEnabled` after the commit, following the event chain of `src/Snugshelf.Server/CLAUDE.md` "Events"
  (constant, visibility rule, stream description, `EventFormatTests`); listed in `staleOn` of `root`, `settings` and
  every item or library view that carries addon content.
  (6) The notification list enrichment and `settings/notifications` read T4's registry (no hard-wired kind switch).
  (7) Tests per the acceptance criteria on views (every slot, tab, route, navigation, settings tab, URL guard
  negative cases for foreign addon and host content, admin view, runtime disable with core default fallback and
  stale event, an admin's root with a library of an unavailable type, a throwing addon route answering 500 with the
  addon id). Home contributions stay `AddHomeHub` (contract 1.0.0); notifications go through notification kinds.

### T5: WebUI for library types and addon notifications
- Goal: the current WebUI offers every registered type, gates by capability, hides types it has no pages for, marks
  unavailable libraries for admins and renders addon notification kinds.
- Owns: `web/src/**` except `web/src/api/schema.gen.ts` (T3 and the main session in wave 3), `web/e2e/**`,
  `web/tests/**`, `web/CLAUDE.md`.
- Depends on: T2, T4 (API and the regenerated `schema.gen.ts` after the wave 2 merge), T3 for nothing.
- Verify: `cd web && npm run lint && npm run typecheck && npm test`, the affected E2E specs, quick verify.
- Brief: Read `web/CLAUDE.md`, `web/src/routes/CLAUDE.md`, `docs/sprache.md` and the work package (decision 7).
  (1) `listLibraryTypes` query in the library area; the create dialog offers every type with its `label`; one fixed
  list `webDrawableLibraryTypes` (movies, shows, clips, youtube) documented in `web/src/routes/CLAUDE.md` replaces
  `libraryTypes`; every other type-name gate becomes a capability check (`hasFolders`, `hasItems`, `listed`,
  `fillerCapable`, `series`, `contentKind`); YouTube pages may keep their YouTube check; Discover categories stay.
  (2) One helper `isDrawableLibrary` in `ui/libraries.ts` and one card filter in `ui/items.ts` used by every item
  list (browse, library, search, collections, playlists, social, surprise, sections, item state lists): libraries of
  non-drawable types are left out of the sidebar, the home carousel choice, the library tabs and every item list; a
  direct item or library link (`routes/item.tsx`, `routes/browse.tsx`, `item/**`) shows the "only in an app" hint;
  the admin library page lists them. (3) Admin marker with tooltip for `typeAvailable: false` (icon rule of `docs/sprache.md`);
  actions the API refuses are disabled. (4) Notifications: an unknown kind renders `text` and links to its item or
  library target when drawable; the prefs list comes from `kinds`. (5) Texts de/en for the new codes
  (`library.type_unavailable`, `cleanup.rule.library_type_unavailable`, `livetv.fillers_unavailable`) and every new
  string; `web/tests/backend-contract.test.ts` green. (6) Unit tests: capability helpers, drawable filter, generic
  notification line, a scan of `web/src/**/*.{ts,tsx}` without tests and locales for library type literals, exempt
  `ui/libraries.ts` (drawable list), `youtube/**`, `integrations/YouTubeSettings.tsx`, `discover/**` (Discover
  categories) and query-key arrays named in the scan, with a negative control (a temporary file with
  `type === 'movies'`); `web/tests/backend-contract.test.ts` reads the new `LiveTv.Notices` and libraries code; adjust E2E specs that create libraries. (7) List the changed screens in the report for the design
  sync.

### T6: Docs, decision, test plan, design sync (main session)
- Goal: docs describe the built state, D168 is recorded, the design matches the WebUI, the roadmap task is ticked.
- Owns: `docs/features/ADDONS.md`, `docs/features/VIEWS.md`, `docs/features/DATA_MODEL.md`, `docs/ARCHITECTURE.md`,
  `docs/OPEN_QUESTIONS.md`, `docs/release/TESTPLAN.md`, `docs/README.md`, `docs/ROADMAP.md`, `CLAUDE.md`,
  `src/CLAUDE.md`, `src/Snugshelf.Server/CLAUDE.md`, `src/Snugshelf.Core/CLAUDE.md` (the notification kind registry
  after T2's edit), `tests/CLAUDE.md`,
  `docs/features/DELETION_RULES.md`, `docs/features/LIVE_TV.md`.
- Depends on: T3, T5.
- Verify: `wc -c` of every touched CLAUDE.md within budget, `/developer-index check` clean, design-cli status synced,
  quick verify.
- Brief: D168 after D167 with decisions 1 to 10, the bottleneck note and the answers to D165's open points;
  `src/CLAUDE.md` core rule on library types (contract `ILibraryType`, exposed as `ILibraryTypeHandler` through
  `ILibraryTypeRegistry`); DELETION_RULES (DryRun reason `LibraryTypeUnavailable`), LIVE_TV (fillers of unavailable
  library types); ADDONS.md 5.1 (`home` slot = `AddHomeHub`, `notifications` slot = notification kinds);
  ADDONS.md 1.1 (transport to 1.2), 2.1 as built 1.3.0 (with the core/contract mapping table; D161 (7) sentence amended), 3 rows
  for library types, views, notification kinds, translations and named endpoints, 4.1 checked keys, 4.3 runtime
  disable rule, 5.1 to 5.5 as built, 9.2 rows 1, 2 and 7 as built, 10 (legacy paths with the video/youtube plan,
  named endpoints), 11; VIEWS.md 8.1 to 8.3 (navigation, tabs, YouTube row: moved by the YouTube addon plan), 9.2
  (`text`), 9.3; DATA_MODEL (wider keys), ARCHITECTURE (library types, notifications, exit code), `src/CLAUDE.md`
  (notification transports later); TESTPLAN section: by-hand check on `:edge` (type list in the dialog, existing
  libraries and notifications unchanged, settings tabs unchanged) and a mixed-states row (a generated client with the
  old `ItemKind` enum against the new server; the migration is only reversible by a restore after going live); the
  design sync of T5's screens; tick the roadmap task.

## Waves

- Wave 1: T1
- Before wave 2: T0 (main session, on the plan branch)
- Wave 2: T2, T4
- Wave 3: T3, T5
- Wave 4: T6 (main session)

After each wave the main session merges the agent branches into the plan branch one after another, regenerates
`docs/api/openapi.json` and `web/src/api/schema.gen.ts` once (Debug build, `npm run api:generate`), adds the
`AddAddonNotificationKinds()` call after wave 2, runs `plan-cli merge-check` and `VERIFY_LEVEL=quick node
.claude/verify.js`. Shared files: in wave 2 the regenerated API files are T2's (T4 does not commit them) and the lock
files are T2's; T3 and T5 share none (`schema.gen.ts` is T3's in wave 3, T5 pulls it after the merge). `AddonFailureGuard.cs` and `AddonHostServices.Registration.cs` pass from T2 (wave 2)
to T3 (wave 3).

## Tests to add

- Abstractions: name and engine rules (32-character kind accepted, 33 refused, `Book` refused; container with engine
  refused, playable without engine refused), parse result round trips, `BaselineTests` 1.3.0.
- Loader: every refusal of the acceptance criterion with the reason naming the colliding name and owner; translation
  fallback (`de` missing -> `en`, both missing -> key); invalid ICU refuses; library type without `en` label refuses;
  named endpoint operation id `org.example.books:notify` in the addon OpenAPI.
- Registry: freeze before step 9 (a test slot-12 step reads `books`), access before the freeze throws, built-in
  conflict exit code; golden comparison of the four built-in types' kinds and parse results before and after the
  move onto the contract (`LibraryTypes.Video.Tests` parser tables unchanged).
- Library types: scan result counts and index numbers of the fixture folder; the chain without volume is one scan
  error and the other files are imported; `shelfColor` of 21 characters answers 400 `org.example.books.shelf_color_invalid`.
- 9.2 rows: one host test per row with concrete answers (list contents for a non-admin, 404s, `typeAvailable`, 409
  code, job counter `typeUnavailable` 1, rule `DryRun` plus notice code and scope, channel without fillers plus notice
  scope, notifications hidden and back, pref kept).
- `listLibraryTypes`: exact list (movies, shows, clips, youtube, books) with labels de and en, non-admin allowed.
- Views: golden comparison of built-in documents; per addon contribution a resolved document for a primitive-only
  catalogue with every URL valid; foreign addon endpoint removed; admin section only with `admin: true`; slot order;
  navigation position by `SidebarOrder`; runtime disable (404 route, core default item view with `page-reader`,
  stale event); a slot section sleeping 6 s is left out within the limit; a throwing addon route answers 500
  `server.internal_error` with `detail` `org.example.books`; golden views of T0 unchanged in all four catalogues.
- Cleanup: a rule over one available and one unavailable library goes to DryRun.
- Notifications: publish, prefs off, list `text` de/en, invisible target hidden, unregistered kind refused, disabled
  addon rows hidden and back, pref kept across a core pref change.
- Addon problems: `shelf_full` de and en, French request -> en, no translation -> no `detail`.
- Migration: long values on both providers; `Down` refusal on a long kind.
- Architecture: source scans for `IEnumerable<ILibraryTypeHandler>` and `NotificationKinds.All`, each with a negative
  control; layering rule `LibraryTypes.Video` -> abstractions.
- WebUI: capability helpers, drawable filter, generic notification line, literal scan with negative control, E2E
  library creation with a type from the list.

## Doc artifacts to update

- `docs/features/ADDONS.md`, `docs/features/VIEWS.md`, `docs/features/DATA_MODEL.md`, `docs/ARCHITECTURE.md`,
  `docs/OPEN_QUESTIONS.md` (D168), `docs/release/TESTPLAN.md`, `docs/api/breaking-allowed.txt` (T2),
  `docs/README.md` if a document is added.
- `CLAUDE.md` (fixture row), `src/CLAUDE.md`, `src/Snugshelf.Addons.Abstractions/CLAUDE.md` (T1),
  `src/Snugshelf.Server/Addons/CLAUDE.md` (T1), `src/Snugshelf.Core/CLAUDE.md` (T2), `src/Snugshelf.Cleanup/CLAUDE.md`
  (T2), `src/Snugshelf.Metadata/Items/CLAUDE.md` (T2), `src/Snugshelf.Data/Notifications/CLAUDE.md` (T4),
  `src/Snugshelf.Server/Views/CLAUDE.md` (T3), `src/Snugshelf.Metadata/Refresh/CLAUDE.md`,
  `src/Snugshelf.Integrations/CLAUDE.md`, `src/Snugshelf.Scanning/CLAUDE.md` (T2), `src/Snugshelf.Server/CLAUDE.md`,
  `tests/CLAUDE.md` (T6), `web/CLAUDE.md`, `web/src/routes/CLAUDE.md`, `web/src/livetv/CLAUDE.md` (T5).
- The linked design (T6, design sync of T5's screens).
- `docs/ROADMAP.md`: tick "Addon extension points, library types and views (contract 1.3.0)" on the plan branch.

## Verification steps

- Per task its verify line; after each wave `plan-cli merge-check 2026-12-20-m8-ext-library-types` and
  `VERIFY_LEVEL=quick node .claude/verify.js` in the plan worktree.
- Before the audit: the IntegrationTests classes of the tests above on SQLite and on Postgres via `SNUGSHELF_TEST_PG`
  (container on the Docker host, removed afterwards); `cd web && npm run api:check`;
  `CI_COMMIT_BEFORE_SHA=3ca565d7 node tools/ci/openapi-breaking.mjs parent` with oasdiff 1.43.0 from a scratch folder.
- Audit with `plan-vs-implementation-auditor`, then a green quick verify for exactly the final tree.
- After `plan-cli merge` and the developer's push: the origin/main pipeline (qualified CI) is the full run; watch it
  with ci-watch.
