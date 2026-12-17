---
title: "M8 wave 2: neutral item kinds with roles"
status: active
roadmap: "Neutral item kinds (D165): `ItemKind` as strings registered by the library type with a neutral role from a fixed core list (standalone, series, series group, series entry) plus flags (progress, filler-capable, listed) and a content kind; every core feature (scan, play target and next episode, progress, Live TV, cleanup, search, import matching, home, collections, playlists) decides by role, never by kind name, and library type name gates become capability checks over the type's kinds (YouTube excepted); stored values lowercase in `Item.Kind` (migration, both providers), import keeps its own vocabulary `ImportItemKind`; the API keeps today's values"
roadmap_reason: 
claims: [docs/OPEN_QUESTIONS.md, docs/api/openapi.json, docs/features/ADDONS.md, docs/features/DATA_MODEL.md, src/Snugshelf.Cleanup/Actions/DeleteViaArr/DeleteViaArrAction.cs, src/Snugshelf.Cleanup/Rules/CleanupMatcher.cs, src/Snugshelf.Cleanup/Rules/CleanupSnapshots.cs, src/Snugshelf.Cleanup/Runs/CleanupRunner.cs, src/Snugshelf.Core/Entities/Import.cs, src/Snugshelf.Core/Entities/Item.cs, src/Snugshelf.Core/Import/ImportContracts.cs, src/Snugshelf.Core/Items/Kinds/**, src/Snugshelf.Core/Libraries/ILibraryTypeHandler.cs, src/Snugshelf.Core/Metadata/MetadataContracts.cs, src/Snugshelf.Data.Postgres/Migrations/**, src/Snugshelf.Data.Sqlite/Migrations/**, src/Snugshelf.Data/Configurations/ImportConfigurations.cs, src/Snugshelf.Data/Configurations/LibraryConfigurations.cs, src/Snugshelf.Data/Items/Kinds/**, src/Snugshelf.Data/Items/UserItemStateService.cs, src/Snugshelf.Data/Items/UserStates.cs, src/Snugshelf.Data/LiveTv/ClipQueries.cs, src/Snugshelf.Data/Social/RecommendationService.cs, src/Snugshelf.Data/Social/ReviewService.cs, src/Snugshelf.Import/Export/UserExporter.cs, src/Snugshelf.Import/ImportViews.cs, src/Snugshelf.Import/Matching/ImportMatcher.cs, src/Snugshelf.Import/Matching/SourceSnapshot.cs, src/Snugshelf.Import/Plex/PlexSource.cs, src/Snugshelf.Import/Rematch/ImportRematchJob.cs, src/Snugshelf.Import/Rematch/RematchModels.cs, src/Snugshelf.Import/Runs/ImportRunJob.cs, src/Snugshelf.Import/SelfImport/PlaylistImporter.cs, src/Snugshelf.Import/Sync/HistorySync.cs, src/Snugshelf.Import/Testing/TestWatchHistorySource.cs, src/Snugshelf.Import/Watchlists/WatchlistApplier.cs, src/Snugshelf.Integrations/Requests/RequestViews.cs, src/Snugshelf.LibraryTypes.Video/**, src/Snugshelf.LibraryTypes.Video/AnimeSettingsValidator.cs, src/Snugshelf.LibraryTypes.Video/ClipPathParser.cs, src/Snugshelf.LibraryTypes.Video/ClipSettingsValidator.cs, src/Snugshelf.LibraryTypes.Video/MoviePathParser.cs, src/Snugshelf.LibraryTypes.Video/ShowPathParser.cs, src/Snugshelf.Metadata/**, src/Snugshelf.Metadata/Collections/CollectionMembers.cs, src/Snugshelf.Metadata/Collections/CollectionService.cs, src/Snugshelf.Metadata/Collections/LibraryPeopleService.cs, src/Snugshelf.Metadata/Discover/DiscoverService.cs, src/Snugshelf.Metadata/Discover/LocalTitles.cs, src/Snugshelf.Metadata/Home/FeaturedCandidateCache.cs, src/Snugshelf.Metadata/Home/FeaturedHub.cs, src/Snugshelf.Metadata/Home/RecentlyAddedHub.cs, src/Snugshelf.Metadata/Items/AdminContentService.cs, src/Snugshelf.Metadata/Items/ItemExtras.cs, src/Snugshelf.Metadata/Items/ItemQueries.cs, src/Snugshelf.Metadata/Items/ItemService.PlayTarget.cs, src/Snugshelf.Metadata/Items/ItemService.Sync.cs, src/Snugshelf.Metadata/Items/ItemService.cs, src/Snugshelf.Metadata/MetadataSettings.cs, src/Snugshelf.Metadata/Notifications/EpisodeAirCheckJob.cs, src/Snugshelf.Metadata/Notifications/EpisodeNotifiers.cs, src/Snugshelf.Metadata/People/PersonService.cs, src/Snugshelf.Metadata/Playlists/PlaylistService.cs, src/Snugshelf.Metadata/Refresh/MetadataRefresher.Reactivation.cs, src/Snugshelf.Metadata/Refresh/MetadataRefresher.Themes.cs, src/Snugshelf.Metadata/Refresh/MetadataRefresher.Versions.cs, src/Snugshelf.Metadata/Refresh/MetadataRefresher.cs, src/Snugshelf.Metadata/Similar/SimilarItemsService.cs, src/Snugshelf.Metadata/Surprise/SurpriseService.cs, src/Snugshelf.Scanning/LibraryScanner.cs, src/Snugshelf.Server/Addons/Hosting/AddonItemQuery.cs, src/Snugshelf.Server/Api/ActivityEndpoints.cs, src/Snugshelf.Server/Api/ItemEndpoints.cs, src/Snugshelf.Server/Api/PlaybackEndpoints.cs, src/Snugshelf.Server/Iptv/IptvGuideReader.cs, src/Snugshelf.Server/Search/ItemSearch.cs, src/Snugshelf.Server/Views/Engine/DefaultBuilders.cs, src/Snugshelf.Server/Views/Engine/ViewBuilders.cs, src/Snugshelf.Server/Views/Kinds/Library/ShelfLibraryViewBuilder.cs, src/Snugshelf.Server/Views/Kinds/Video/VideoItemViewBuilders.cs, src/Snugshelf.Server/Views/Kinds/Video/VideoSections.cs, src/Snugshelf.Server/Views/Routes/Browse/SearchViewRoute.cs, src/Snugshelf.Streaming/LiveTv/Schedule/**, src/Snugshelf.Streaming/LiveTv/Schedule/Api/ChannelAudioPinService.cs, src/Snugshelf.Streaming/LiveTv/Schedule/Api/LiveTvChannelService.Schedule.cs, src/Snugshelf.Streaming/LiveTv/Schedule/ChannelRatingCalculator.cs, src/Snugshelf.Streaming/LiveTv/Schedule/Engine/Fillers/FillerRules.cs, src/Snugshelf.Streaming/LiveTv/Schedule/Engine/Model/EngineInput.cs, src/Snugshelf.Streaming/LiveTv/Schedule/Engine/Sequencer/MultiPartUnits.cs, src/Snugshelf.Streaming/LiveTv/Stitch/ChannelProgramItems.cs, src/Snugshelf.Streaming/Playback/DecideFlow.cs, src/Snugshelf.Streaming/Progress/**, src/Snugshelf.Streaming/Progress/ContinueWatchingHub.cs, src/Snugshelf.Streaming/Progress/NextUpHub.cs, src/Snugshelf.Streaming/Progress/ProgressSink.cs, src/Snugshelf.Streaming/Trickplay/TrickplayJobHandler.cs, src/Snugshelf.Streaming/Trickplay/TrickplayService.cs, tests/Snugshelf.ArchitectureTests/ItemKindNames.cs, tests/Snugshelf.Cleanup.Tests/Rules/CleanupEvaluatorTests.cs, tests/Snugshelf.Cleanup.Tests/Rules/RuleFixtures.cs, tests/Snugshelf.Core.Tests/Items/Kinds/**, tests/Snugshelf.Import.Tests/Plex/PlexItemsTests.cs, tests/Snugshelf.Import.Tests/Plex/PlexStatesTests.cs, tests/Snugshelf.Import.Tests/Runs/MovedStateRuleTests.cs, tests/Snugshelf.Import.Tests/Runs/RunBuildingBlocksTests.cs, tests/Snugshelf.Import.Tests/SourceSnapshotTests.cs, tests/Snugshelf.IntegrationTests/Addons/AddonSchemaTests.cs, tests/Snugshelf.IntegrationTests/Addons/AddonStoreHostTests.cs, tests/Snugshelf.IntegrationTests/Addons/AddonStoreLifecycleTests.cs, tests/Snugshelf.IntegrationTests/Addons/AddonStoreTests.cs, tests/Snugshelf.IntegrationTests/Addons/HostCatalogEventTests.cs, tests/Snugshelf.IntegrationTests/Addons/RegistryEventTests.cs, tests/Snugshelf.IntegrationTests/Addons/RegistryTests.cs, tests/Snugshelf.IntegrationTests/Addons/ThemeSourceTests.cs, tests/Snugshelf.IntegrationTests/Admin/AdminContentTests.cs, tests/Snugshelf.IntegrationTests/Benchmarks/ArrBulkBenchmark.cs, tests/Snugshelf.IntegrationTests/Benchmarks/BenchmarkSupport.cs, tests/Snugshelf.IntegrationTests/Benchmarks/ImageBenchmark.cs, tests/Snugshelf.IntegrationTests/Benchmarks/RematchBenchmark.cs, tests/Snugshelf.IntegrationTests/Browse/BrowseBenchmark.cs, tests/Snugshelf.IntegrationTests/Browse/BrowseSeed.cs, tests/Snugshelf.IntegrationTests/Browse/BrowseTests.cs, tests/Snugshelf.IntegrationTests/Cleanup/Actions/ActionFixture.cs, tests/Snugshelf.IntegrationTests/Cleanup/ArrDelete/ArrDeleteHost.cs, tests/Snugshelf.IntegrationTests/Cleanup/ArrOwnershipUpgradeTests.cs, tests/Snugshelf.IntegrationTests/Cleanup/Candidates/CandidateHost.cs, tests/Snugshelf.IntegrationTests/Cleanup/Candidates/KeepAndHubTests.cs, tests/Snugshelf.IntegrationTests/Cleanup/CleanupApiTests.cs, tests/Snugshelf.IntegrationTests/Cleanup/CleanupArrOwnershipTests.cs, tests/Snugshelf.IntegrationTests/Cleanup/CleanupContractTests.cs, tests/Snugshelf.IntegrationTests/Cleanup/CleanupDataTests.cs, tests/Snugshelf.IntegrationTests/Cleanup/CleanupLifecycleTests.cs, tests/Snugshelf.IntegrationTests/Cleanup/CleanupStepLoopTests.cs, tests/Snugshelf.IntegrationTests/Cleanup/EndToEnd/CleanupEndToEndHost.cs, tests/Snugshelf.IntegrationTests/Cleanup/Rules/CleanupMatcherTests.cs, tests/Snugshelf.IntegrationTests/Cleanup/Rules/CleanupPreviewBenchmark.cs, tests/Snugshelf.IntegrationTests/Cleanup/Rules/RuleHostExtensions.cs, tests/Snugshelf.IntegrationTests/Devices/ApiKeyAdminViewTests.cs, tests/Snugshelf.IntegrationTests/Etags/EtagScene.cs, tests/Snugshelf.IntegrationTests/History/HistoryTests.cs, tests/Snugshelf.IntegrationTests/Home/FeaturedCandidateCacheTests.cs, tests/Snugshelf.IntegrationTests/Home/HomeCarouselChoiceTests.cs, tests/Snugshelf.IntegrationTests/Home/HomeTests.cs, tests/Snugshelf.IntegrationTests/Home/LibraryHomeTests.cs, tests/Snugshelf.IntegrationTests/Housekeeping/HousekeepingTests.cs, tests/Snugshelf.IntegrationTests/Import/Export/UserExportTests.cs, tests/Snugshelf.IntegrationTests/Import/ImportHarness.cs, tests/Snugshelf.IntegrationTests/Import/ImportSchemaTests.cs, tests/Snugshelf.IntegrationTests/Import/Plex/PlexSelfImportTests.cs, tests/Snugshelf.IntegrationTests/Import/Rematch/ManualMatchTests.cs, tests/Snugshelf.IntegrationTests/Import/Rematch/RematchTests.cs, tests/Snugshelf.IntegrationTests/Import/Runs/ImportMatchingAndSyncTests.cs, tests/Snugshelf.IntegrationTests/Import/Runs/RunHarness.cs, tests/Snugshelf.IntegrationTests/Import/Sources/ImportMaintenanceJobTests.cs, tests/Snugshelf.IntegrationTests/Import/Sources/ImportSourceLifecycleTests.cs, tests/Snugshelf.IntegrationTests/Iptv/IptvGuideTests.cs, tests/Snugshelf.IntegrationTests/ItemState/ItemStateSeed.cs, tests/Snugshelf.IntegrationTests/ItemState/ItemStateTests.cs, tests/Snugshelf.IntegrationTests/Items/ItemExtrasTests.cs, tests/Snugshelf.IntegrationTests/Items/ItemUserViewTests.cs, tests/Snugshelf.IntegrationTests/Items/NonAdminViewerTests.cs, tests/Snugshelf.IntegrationTests/Items/PlayTargetTests.cs, tests/Snugshelf.IntegrationTests/Kinds/**, tests/Snugshelf.IntegrationTests/Libraries/LibraryTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/AudioPins/AudioPinApiTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/ClipBrowseTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/ClipExclusionTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/ClipQueriesTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/ClipRatingTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/ClipScanTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/ClipTagApiTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/LiveTvParticipantTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/LiveTvSchemaTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/Play/LivePlayRig.cs, tests/Snugshelf.IntegrationTests/LiveTv/Runs/Engine/LiveRunRig.cs, tests/Snugshelf.IntegrationTests/LiveTv/Schedule/ChannelApiTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/Schedule/ExportTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/Schedule/GuideApiTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/Schedule/MaintenanceTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/Schedule/RatingTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/Schedule/ScheduleApiTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/Schedule/ScheduleRig.cs, tests/Snugshelf.IntegrationTests/LiveTv/Schedule/TriggerTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/Schedule/VersionChaptersDbTests.cs, tests/Snugshelf.IntegrationTests/Metadata/AgeRatingTests.cs, tests/Snugshelf.IntegrationTests/Metadata/CastTests.cs, tests/Snugshelf.IntegrationTests/Metadata/DiscoverTests.cs, tests/Snugshelf.IntegrationTests/Metadata/ImageSignTests.cs, tests/Snugshelf.IntegrationTests/Metadata/ItemHost.cs, tests/Snugshelf.IntegrationTests/Metadata/ItemPatchTests.cs, tests/Snugshelf.IntegrationTests/Metadata/MetadataLanguageTests.cs, tests/Snugshelf.IntegrationTests/Metadata/MetadataTests.cs, tests/Snugshelf.IntegrationTests/Metadata/OriginalLanguageTests.cs, tests/Snugshelf.IntegrationTests/Metadata/PersonPhotoTests.cs, tests/Snugshelf.IntegrationTests/Metadata/ReactivationHarness.cs, tests/Snugshelf.IntegrationTests/Metadata/ReactivationTests.cs, tests/Snugshelf.IntegrationTests/Metadata/RefreshEnqueueTests.cs, tests/Snugshelf.IntegrationTests/Metadata/RematchTests.cs, tests/Snugshelf.IntegrationTests/Metadata/ThemeTests.cs, tests/Snugshelf.IntegrationTests/Metadata/TopLevelTests.cs, tests/Snugshelf.IntegrationTests/Metadata/Versions/VersionsTests.cs, tests/Snugshelf.IntegrationTests/Notifications/EpisodeAirCheckTests.cs, tests/Snugshelf.IntegrationTests/Notifications/EpisodeOnShelfTests.cs, tests/Snugshelf.IntegrationTests/Notifications/NotificationTests.cs, tests/Snugshelf.IntegrationTests/Playback/Direct/DirectPlayMemoryTests.cs, tests/Snugshelf.IntegrationTests/Playback/Direct/DirectPlayTests.cs, tests/Snugshelf.IntegrationTests/Playback/PlaybackDataTests.cs, tests/Snugshelf.IntegrationTests/Playback/PlaybackHarness.cs, tests/Snugshelf.IntegrationTests/Playback/Progress/HubTests.cs, tests/Snugshelf.IntegrationTests/Playback/Sessions/SessionKit.cs, tests/Snugshelf.IntegrationTests/Playback/TrickplayTests.cs, tests/Snugshelf.IntegrationTests/Playlists/PlaylistTests.cs, tests/Snugshelf.IntegrationTests/Purge/ItemThemeParticipantTests.cs, tests/Snugshelf.IntegrationTests/Purge/LibraryDeleteBenchmark.cs, tests/Snugshelf.IntegrationTests/Purge/PurgeTests.cs, tests/Snugshelf.IntegrationTests/Purge/SocialRowsTests.cs, tests/Snugshelf.IntegrationTests/Requests/RequestRig.cs, tests/Snugshelf.IntegrationTests/Scanning/ScanTests.cs, tests/Snugshelf.IntegrationTests/Search/SearchBenchmark.cs, tests/Snugshelf.IntegrationTests/Search/SearchEndpointTests.cs, tests/Snugshelf.IntegrationTests/Search/SearchIndexTests.cs, tests/Snugshelf.IntegrationTests/Similar/SimilarItemsTests.cs, tests/Snugshelf.IntegrationTests/Social/ReviewTests.cs, tests/Snugshelf.IntegrationTests/Surprise/SurpriseTests.cs, tests/Snugshelf.IntegrationTests/Sync/AppSyncMigrationTests.cs, tests/Snugshelf.IntegrationTests/Sync/DeltaSyncTests.cs, tests/Snugshelf.IntegrationTests/Sync/ItemIdsBenchmark.cs, tests/Snugshelf.IntegrationTests/Sync/ItemIdsTests.cs, tests/Snugshelf.IntegrationTests/Sync/SyncResetTests.cs, tests/Snugshelf.IntegrationTests/Views/Engine/ViewEndpointTests.cs, tests/Snugshelf.IntegrationTests/Views/Engine/ViewScene.cs, tests/Snugshelf.IntegrationTests/Views/Enrichment/RawItemEnrichmentTests.cs, tests/Snugshelf.IntegrationTests/Views/Routes/Items/ItemViewRouteTests.cs, tests/Snugshelf.LibraryTypes.Video.Tests/**, tests/Snugshelf.LibraryTypes.Video.Tests/ClipSettingsValidatorTests.cs, tests/Snugshelf.LibraryTypes.Video.Tests/ClipsHandlerTests.cs, tests/Snugshelf.LibraryTypes.Video.Tests/ParserTableTests.cs, tests/Snugshelf.Metadata.Tests/MetadataSettingsTests.cs, tests/Snugshelf.Streaming.Tests/LiveTv/Fillers/FillerKit.cs, tests/Snugshelf.Streaming.Tests/LiveTv/Sequencer/ScheduleHarness.cs, web/src/api/schema.gen.ts, tests/Snugshelf.IntegrationTests/Database/TestHost.cs, tests/Snugshelf.Import.Tests/**, src/Snugshelf.Import/**, src/Snugshelf.Cleanup/**, docs/release/TESTPLAN.md, src/Snugshelf.Server/SnugshelfHost.cs, src/Snugshelf.Scanning/Clips/ClipTagService.cs, src/Snugshelf.Server/Libraries/LibraryService.cs, src/Snugshelf.Server/Views/Engine/**, src/Snugshelf.Server/Views/Kinds/Library/**, src/Snugshelf.Server/Views/Kinds/Video/**, src/Snugshelf.Server/Views/Routes/Browse/DiscoverRows.cs, src/Snugshelf.Core/Import/**, src/Snugshelf.Core/Entities/ItemKind.cs, src/Snugshelf.Streaming/Trickplay/**, docs/features/IMPORT.md, docs/features/VIEWS.md, tests/Snugshelf.Cleanup.Tests/**, tests/Snugshelf.IntegrationTests/Import/**, tests/Snugshelf.IntegrationTests/Migrations/PeopleThemeLanguagesMigrationTests.cs, src/Snugshelf.Server/Users/UserAdminService.cs, src/Snugshelf.Server/Views/Routes/Other/SettingsHomeViewRoute.cs, src/Snugshelf.Server/Views/Root/RootViewRoute.cs, tests/Snugshelf.ArchitectureTests/ItemKindNames*, src/Snugshelf.Server/Views/Enrichment/ItemEnrichers.cs, src/Snugshelf.Server/Api/IptvEndpoints.cs, src/Snugshelf.Server/Addons/Hosting/AddonServiceProviderFactory.cs, src/Snugshelf.Server/Api/SearchReader.cs, tests/Snugshelf.Server.Tests/Views/Enrichment/EnrichmentRig.cs, tests/Snugshelf.Metadata.Tests/TestKinds.cs, tests/Snugshelf.Streaming.Tests/TestKinds.cs, src/Snugshelf.Data/Cleanup/KeepExportPart.cs]
shared: [docs/ROADMAP.md, CLAUDE.md, src/Snugshelf.Core/CLAUDE.md, src/Snugshelf.Data/CLAUDE.md, src/Snugshelf.Server/Views/CLAUDE.md, src/Snugshelf.Metadata/CLAUDE.md, src/Snugshelf.Metadata/Items/CLAUDE.md, src/Snugshelf.Streaming/CLAUDE.md, src/Snugshelf.Streaming/LiveTv/Schedule/CLAUDE.md, src/Snugshelf.Import/CLAUDE.md, src/Snugshelf.Cleanup/Rules/CLAUDE.md, src/Snugshelf.Server/Api/CLAUDE.md, docs/README.md, src/Snugshelf.Scanning/CLAUDE.md, src/Snugshelf.Server/Views/Enrichment/CLAUDE.md, docs/plans/2026-12-17-m8-neutral-item-kinds.md, docs/workpackages/2026-12-17-m8-neutral-item-kinds.md]
depends_on: []
migrations: true
---

# M8 wave 2: neutral item kinds with roles

Work package: [2026-12-17-m8-neutral-item-kinds](../workpackages/2026-12-17-m8-neutral-item-kinds.md)

## Linked roadmap task

<!-- generated by plan-cli from the frontmatter, do not edit -->
- Neutral item kinds (D165): `ItemKind` as strings registered by the library type with a neutral role from a fixed core list (standalone, series, series group, series entry) plus flags (progress, filler-capable, listed) and a content kind; every core feature (scan, play target and next episode, progress, Live TV, cleanup, search, import matching, home, collections, playlists) decides by role, never by kind name, and library type name gates become capability checks over the type's kinds (YouTube excepted); stored values lowercase in `Item.Kind` (migration, both providers), import keeps its own vocabulary `ImportItemKind`; the API keeps today's values

## Claimed files

<!-- generated by plan-cli from the frontmatter, do not edit -->
- `docs/OPEN_QUESTIONS.md`
- `docs/api/openapi.json`
- `docs/features/ADDONS.md`
- `docs/features/DATA_MODEL.md`
- `src/Snugshelf.Cleanup/Actions/DeleteViaArr/DeleteViaArrAction.cs`
- `src/Snugshelf.Cleanup/Rules/CleanupMatcher.cs`
- `src/Snugshelf.Cleanup/Rules/CleanupSnapshots.cs`
- `src/Snugshelf.Cleanup/Runs/CleanupRunner.cs`
- `src/Snugshelf.Core/Entities/Import.cs`
- `src/Snugshelf.Core/Entities/Item.cs`
- `src/Snugshelf.Core/Import/ImportContracts.cs`
- `src/Snugshelf.Core/Items/Kinds/**`
- `src/Snugshelf.Core/Libraries/ILibraryTypeHandler.cs`
- `src/Snugshelf.Core/Metadata/MetadataContracts.cs`
- `src/Snugshelf.Data.Postgres/Migrations/**`
- `src/Snugshelf.Data.Sqlite/Migrations/**`
- `src/Snugshelf.Data/Configurations/ImportConfigurations.cs`
- `src/Snugshelf.Data/Configurations/LibraryConfigurations.cs`
- `src/Snugshelf.Data/Items/Kinds/**`
- `src/Snugshelf.Data/Items/UserItemStateService.cs`
- `src/Snugshelf.Data/Items/UserStates.cs`
- `src/Snugshelf.Data/LiveTv/ClipQueries.cs`
- `src/Snugshelf.Data/Social/RecommendationService.cs`
- `src/Snugshelf.Data/Social/ReviewService.cs`
- `src/Snugshelf.Import/Export/UserExporter.cs`
- `src/Snugshelf.Import/ImportViews.cs`
- `src/Snugshelf.Import/Matching/ImportMatcher.cs`
- `src/Snugshelf.Import/Matching/SourceSnapshot.cs`
- `src/Snugshelf.Import/Plex/PlexSource.cs`
- `src/Snugshelf.Import/Rematch/ImportRematchJob.cs`
- `src/Snugshelf.Import/Rematch/RematchModels.cs`
- `src/Snugshelf.Import/Runs/ImportRunJob.cs`
- `src/Snugshelf.Import/SelfImport/PlaylistImporter.cs`
- `src/Snugshelf.Import/Sync/HistorySync.cs`
- `src/Snugshelf.Import/Testing/TestWatchHistorySource.cs`
- `src/Snugshelf.Import/Watchlists/WatchlistApplier.cs`
- `src/Snugshelf.Integrations/Requests/RequestViews.cs`
- `src/Snugshelf.LibraryTypes.Video/**`
- `src/Snugshelf.LibraryTypes.Video/AnimeSettingsValidator.cs`
- `src/Snugshelf.LibraryTypes.Video/ClipPathParser.cs`
- `src/Snugshelf.LibraryTypes.Video/ClipSettingsValidator.cs`
- `src/Snugshelf.LibraryTypes.Video/MoviePathParser.cs`
- `src/Snugshelf.LibraryTypes.Video/ShowPathParser.cs`
- `src/Snugshelf.Metadata/**`
- `src/Snugshelf.Metadata/Collections/CollectionMembers.cs`
- `src/Snugshelf.Metadata/Collections/CollectionService.cs`
- `src/Snugshelf.Metadata/Collections/LibraryPeopleService.cs`
- `src/Snugshelf.Metadata/Discover/DiscoverService.cs`
- `src/Snugshelf.Metadata/Discover/LocalTitles.cs`
- `src/Snugshelf.Metadata/Home/FeaturedCandidateCache.cs`
- `src/Snugshelf.Metadata/Home/FeaturedHub.cs`
- `src/Snugshelf.Metadata/Home/RecentlyAddedHub.cs`
- `src/Snugshelf.Metadata/Items/AdminContentService.cs`
- `src/Snugshelf.Metadata/Items/ItemExtras.cs`
- `src/Snugshelf.Metadata/Items/ItemQueries.cs`
- `src/Snugshelf.Metadata/Items/ItemService.PlayTarget.cs`
- `src/Snugshelf.Metadata/Items/ItemService.Sync.cs`
- `src/Snugshelf.Metadata/Items/ItemService.cs`
- `src/Snugshelf.Metadata/MetadataSettings.cs`
- `src/Snugshelf.Metadata/Notifications/EpisodeAirCheckJob.cs`
- `src/Snugshelf.Metadata/Notifications/EpisodeNotifiers.cs`
- `src/Snugshelf.Metadata/People/PersonService.cs`
- `src/Snugshelf.Metadata/Playlists/PlaylistService.cs`
- `src/Snugshelf.Metadata/Refresh/MetadataRefresher.Reactivation.cs`
- `src/Snugshelf.Metadata/Refresh/MetadataRefresher.Themes.cs`
- `src/Snugshelf.Metadata/Refresh/MetadataRefresher.Versions.cs`
- `src/Snugshelf.Metadata/Refresh/MetadataRefresher.cs`
- `src/Snugshelf.Metadata/Similar/SimilarItemsService.cs`
- `src/Snugshelf.Metadata/Surprise/SurpriseService.cs`
- `src/Snugshelf.Scanning/LibraryScanner.cs`
- `src/Snugshelf.Server/Addons/Hosting/AddonItemQuery.cs`
- `src/Snugshelf.Server/Api/ActivityEndpoints.cs`
- `src/Snugshelf.Server/Api/ItemEndpoints.cs`
- `src/Snugshelf.Server/Api/PlaybackEndpoints.cs`
- `src/Snugshelf.Server/Iptv/IptvGuideReader.cs`
- `src/Snugshelf.Server/Search/ItemSearch.cs`
- `src/Snugshelf.Server/Views/Engine/DefaultBuilders.cs`
- `src/Snugshelf.Server/Views/Engine/ViewBuilders.cs`
- `src/Snugshelf.Server/Views/Kinds/Library/ShelfLibraryViewBuilder.cs`
- `src/Snugshelf.Server/Views/Kinds/Video/VideoItemViewBuilders.cs`
- `src/Snugshelf.Server/Views/Kinds/Video/VideoSections.cs`
- `src/Snugshelf.Server/Views/Routes/Browse/SearchViewRoute.cs`
- `src/Snugshelf.Streaming/LiveTv/Schedule/**`
- `src/Snugshelf.Streaming/LiveTv/Schedule/Api/ChannelAudioPinService.cs`
- `src/Snugshelf.Streaming/LiveTv/Schedule/Api/LiveTvChannelService.Schedule.cs`
- `src/Snugshelf.Streaming/LiveTv/Schedule/ChannelRatingCalculator.cs`
- `src/Snugshelf.Streaming/LiveTv/Schedule/Engine/Fillers/FillerRules.cs`
- `src/Snugshelf.Streaming/LiveTv/Schedule/Engine/Model/EngineInput.cs`
- `src/Snugshelf.Streaming/LiveTv/Schedule/Engine/Sequencer/MultiPartUnits.cs`
- `src/Snugshelf.Streaming/LiveTv/Stitch/ChannelProgramItems.cs`
- `src/Snugshelf.Streaming/Playback/DecideFlow.cs`
- `src/Snugshelf.Streaming/Progress/**`
- `src/Snugshelf.Streaming/Progress/ContinueWatchingHub.cs`
- `src/Snugshelf.Streaming/Progress/NextUpHub.cs`
- `src/Snugshelf.Streaming/Progress/ProgressSink.cs`
- `src/Snugshelf.Streaming/Trickplay/TrickplayJobHandler.cs`
- `src/Snugshelf.Streaming/Trickplay/TrickplayService.cs`
- `tests/Snugshelf.ArchitectureTests/ItemKindNames.cs`
- `tests/Snugshelf.Cleanup.Tests/Rules/CleanupEvaluatorTests.cs`
- `tests/Snugshelf.Cleanup.Tests/Rules/RuleFixtures.cs`
- `tests/Snugshelf.Core.Tests/Items/Kinds/**`
- `tests/Snugshelf.Import.Tests/Plex/PlexItemsTests.cs`
- `tests/Snugshelf.Import.Tests/Plex/PlexStatesTests.cs`
- `tests/Snugshelf.Import.Tests/Runs/MovedStateRuleTests.cs`
- `tests/Snugshelf.Import.Tests/Runs/RunBuildingBlocksTests.cs`
- `tests/Snugshelf.Import.Tests/SourceSnapshotTests.cs`
- `tests/Snugshelf.IntegrationTests/Addons/AddonSchemaTests.cs`
- `tests/Snugshelf.IntegrationTests/Addons/AddonStoreHostTests.cs`
- `tests/Snugshelf.IntegrationTests/Addons/AddonStoreLifecycleTests.cs`
- `tests/Snugshelf.IntegrationTests/Addons/AddonStoreTests.cs`
- `tests/Snugshelf.IntegrationTests/Addons/HostCatalogEventTests.cs`
- `tests/Snugshelf.IntegrationTests/Addons/RegistryEventTests.cs`
- `tests/Snugshelf.IntegrationTests/Addons/RegistryTests.cs`
- `tests/Snugshelf.IntegrationTests/Addons/ThemeSourceTests.cs`
- `tests/Snugshelf.IntegrationTests/Admin/AdminContentTests.cs`
- `tests/Snugshelf.IntegrationTests/Benchmarks/ArrBulkBenchmark.cs`
- `tests/Snugshelf.IntegrationTests/Benchmarks/BenchmarkSupport.cs`
- `tests/Snugshelf.IntegrationTests/Benchmarks/ImageBenchmark.cs`
- `tests/Snugshelf.IntegrationTests/Benchmarks/RematchBenchmark.cs`
- `tests/Snugshelf.IntegrationTests/Browse/BrowseBenchmark.cs`
- `tests/Snugshelf.IntegrationTests/Browse/BrowseSeed.cs`
- `tests/Snugshelf.IntegrationTests/Browse/BrowseTests.cs`
- `tests/Snugshelf.IntegrationTests/Cleanup/Actions/ActionFixture.cs`
- `tests/Snugshelf.IntegrationTests/Cleanup/ArrDelete/ArrDeleteHost.cs`
- `tests/Snugshelf.IntegrationTests/Cleanup/ArrOwnershipUpgradeTests.cs`
- `tests/Snugshelf.IntegrationTests/Cleanup/Candidates/CandidateHost.cs`
- `tests/Snugshelf.IntegrationTests/Cleanup/Candidates/KeepAndHubTests.cs`
- `tests/Snugshelf.IntegrationTests/Cleanup/CleanupApiTests.cs`
- `tests/Snugshelf.IntegrationTests/Cleanup/CleanupArrOwnershipTests.cs`
- `tests/Snugshelf.IntegrationTests/Cleanup/CleanupContractTests.cs`
- `tests/Snugshelf.IntegrationTests/Cleanup/CleanupDataTests.cs`
- `tests/Snugshelf.IntegrationTests/Cleanup/CleanupLifecycleTests.cs`
- `tests/Snugshelf.IntegrationTests/Cleanup/CleanupStepLoopTests.cs`
- `tests/Snugshelf.IntegrationTests/Cleanup/EndToEnd/CleanupEndToEndHost.cs`
- `tests/Snugshelf.IntegrationTests/Cleanup/Rules/CleanupMatcherTests.cs`
- `tests/Snugshelf.IntegrationTests/Cleanup/Rules/CleanupPreviewBenchmark.cs`
- `tests/Snugshelf.IntegrationTests/Cleanup/Rules/RuleHostExtensions.cs`
- `tests/Snugshelf.IntegrationTests/Devices/ApiKeyAdminViewTests.cs`
- `tests/Snugshelf.IntegrationTests/Etags/EtagScene.cs`
- `tests/Snugshelf.IntegrationTests/History/HistoryTests.cs`
- `tests/Snugshelf.IntegrationTests/Home/FeaturedCandidateCacheTests.cs`
- `tests/Snugshelf.IntegrationTests/Home/HomeCarouselChoiceTests.cs`
- `tests/Snugshelf.IntegrationTests/Home/HomeTests.cs`
- `tests/Snugshelf.IntegrationTests/Home/LibraryHomeTests.cs`
- `tests/Snugshelf.IntegrationTests/Housekeeping/HousekeepingTests.cs`
- `tests/Snugshelf.IntegrationTests/Import/Export/UserExportTests.cs`
- `tests/Snugshelf.IntegrationTests/Import/ImportHarness.cs`
- `tests/Snugshelf.IntegrationTests/Import/ImportSchemaTests.cs`
- `tests/Snugshelf.IntegrationTests/Import/Plex/PlexSelfImportTests.cs`
- `tests/Snugshelf.IntegrationTests/Import/Rematch/ManualMatchTests.cs`
- `tests/Snugshelf.IntegrationTests/Import/Rematch/RematchTests.cs`
- `tests/Snugshelf.IntegrationTests/Import/Runs/ImportMatchingAndSyncTests.cs`
- `tests/Snugshelf.IntegrationTests/Import/Runs/RunHarness.cs`
- `tests/Snugshelf.IntegrationTests/Import/Sources/ImportMaintenanceJobTests.cs`
- `tests/Snugshelf.IntegrationTests/Import/Sources/ImportSourceLifecycleTests.cs`
- `tests/Snugshelf.IntegrationTests/Iptv/IptvGuideTests.cs`
- `tests/Snugshelf.IntegrationTests/ItemState/ItemStateSeed.cs`
- `tests/Snugshelf.IntegrationTests/ItemState/ItemStateTests.cs`
- `tests/Snugshelf.IntegrationTests/Items/ItemExtrasTests.cs`
- `tests/Snugshelf.IntegrationTests/Items/ItemUserViewTests.cs`
- `tests/Snugshelf.IntegrationTests/Items/NonAdminViewerTests.cs`
- `tests/Snugshelf.IntegrationTests/Items/PlayTargetTests.cs`
- `tests/Snugshelf.IntegrationTests/Kinds/**`
- `tests/Snugshelf.IntegrationTests/Libraries/LibraryTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/AudioPins/AudioPinApiTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/ClipBrowseTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/ClipExclusionTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/ClipQueriesTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/ClipRatingTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/ClipScanTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/ClipTagApiTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/LiveTvParticipantTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/LiveTvSchemaTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/Play/LivePlayRig.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/Runs/Engine/LiveRunRig.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/Schedule/ChannelApiTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/Schedule/ExportTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/Schedule/GuideApiTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/Schedule/MaintenanceTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/Schedule/RatingTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/Schedule/ScheduleApiTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/Schedule/ScheduleRig.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/Schedule/TriggerTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/Schedule/VersionChaptersDbTests.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/AgeRatingTests.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/CastTests.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/DiscoverTests.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/ImageSignTests.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/ItemHost.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/ItemPatchTests.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/MetadataLanguageTests.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/MetadataTests.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/OriginalLanguageTests.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/PersonPhotoTests.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/ReactivationHarness.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/ReactivationTests.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/RefreshEnqueueTests.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/RematchTests.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/ThemeTests.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/TopLevelTests.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/Versions/VersionsTests.cs`
- `tests/Snugshelf.IntegrationTests/Notifications/EpisodeAirCheckTests.cs`
- `tests/Snugshelf.IntegrationTests/Notifications/EpisodeOnShelfTests.cs`
- `tests/Snugshelf.IntegrationTests/Notifications/NotificationTests.cs`
- `tests/Snugshelf.IntegrationTests/Playback/Direct/DirectPlayMemoryTests.cs`
- `tests/Snugshelf.IntegrationTests/Playback/Direct/DirectPlayTests.cs`
- `tests/Snugshelf.IntegrationTests/Playback/PlaybackDataTests.cs`
- `tests/Snugshelf.IntegrationTests/Playback/PlaybackHarness.cs`
- `tests/Snugshelf.IntegrationTests/Playback/Progress/HubTests.cs`
- `tests/Snugshelf.IntegrationTests/Playback/Sessions/SessionKit.cs`
- `tests/Snugshelf.IntegrationTests/Playback/TrickplayTests.cs`
- `tests/Snugshelf.IntegrationTests/Playlists/PlaylistTests.cs`
- `tests/Snugshelf.IntegrationTests/Purge/ItemThemeParticipantTests.cs`
- `tests/Snugshelf.IntegrationTests/Purge/LibraryDeleteBenchmark.cs`
- `tests/Snugshelf.IntegrationTests/Purge/PurgeTests.cs`
- `tests/Snugshelf.IntegrationTests/Purge/SocialRowsTests.cs`
- `tests/Snugshelf.IntegrationTests/Requests/RequestRig.cs`
- `tests/Snugshelf.IntegrationTests/Scanning/ScanTests.cs`
- `tests/Snugshelf.IntegrationTests/Search/SearchBenchmark.cs`
- `tests/Snugshelf.IntegrationTests/Search/SearchEndpointTests.cs`
- `tests/Snugshelf.IntegrationTests/Search/SearchIndexTests.cs`
- `tests/Snugshelf.IntegrationTests/Similar/SimilarItemsTests.cs`
- `tests/Snugshelf.IntegrationTests/Social/ReviewTests.cs`
- `tests/Snugshelf.IntegrationTests/Surprise/SurpriseTests.cs`
- `tests/Snugshelf.IntegrationTests/Sync/AppSyncMigrationTests.cs`
- `tests/Snugshelf.IntegrationTests/Sync/DeltaSyncTests.cs`
- `tests/Snugshelf.IntegrationTests/Sync/ItemIdsBenchmark.cs`
- `tests/Snugshelf.IntegrationTests/Sync/ItemIdsTests.cs`
- `tests/Snugshelf.IntegrationTests/Sync/SyncResetTests.cs`
- `tests/Snugshelf.IntegrationTests/Views/Engine/ViewEndpointTests.cs`
- `tests/Snugshelf.IntegrationTests/Views/Engine/ViewScene.cs`
- `tests/Snugshelf.IntegrationTests/Views/Enrichment/RawItemEnrichmentTests.cs`
- `tests/Snugshelf.IntegrationTests/Views/Routes/Items/ItemViewRouteTests.cs`
- `tests/Snugshelf.LibraryTypes.Video.Tests/**`
- `tests/Snugshelf.LibraryTypes.Video.Tests/ClipSettingsValidatorTests.cs`
- `tests/Snugshelf.LibraryTypes.Video.Tests/ClipsHandlerTests.cs`
- `tests/Snugshelf.LibraryTypes.Video.Tests/ParserTableTests.cs`
- `tests/Snugshelf.Metadata.Tests/MetadataSettingsTests.cs`
- `tests/Snugshelf.Streaming.Tests/LiveTv/Fillers/FillerKit.cs`
- `tests/Snugshelf.Streaming.Tests/LiveTv/Sequencer/ScheduleHarness.cs`
- `web/src/api/schema.gen.ts`
- `tests/Snugshelf.IntegrationTests/Database/TestHost.cs`
- `tests/Snugshelf.Import.Tests/**`
- `src/Snugshelf.Import/**`
- `src/Snugshelf.Cleanup/**`
- `docs/release/TESTPLAN.md`
- `src/Snugshelf.Server/SnugshelfHost.cs`
- `src/Snugshelf.Scanning/Clips/ClipTagService.cs`
- `src/Snugshelf.Server/Libraries/LibraryService.cs`
- `src/Snugshelf.Server/Views/Engine/**`
- `src/Snugshelf.Server/Views/Kinds/Library/**`
- `src/Snugshelf.Server/Views/Kinds/Video/**`
- `src/Snugshelf.Server/Views/Routes/Browse/DiscoverRows.cs`
- `src/Snugshelf.Core/Import/**`
- `src/Snugshelf.Core/Entities/ItemKind.cs`
- `src/Snugshelf.Streaming/Trickplay/**`
- `docs/features/IMPORT.md`
- `docs/features/VIEWS.md`
- `tests/Snugshelf.Cleanup.Tests/**`
- `tests/Snugshelf.IntegrationTests/Import/**`
- `tests/Snugshelf.IntegrationTests/Migrations/PeopleThemeLanguagesMigrationTests.cs`
- `src/Snugshelf.Server/Users/UserAdminService.cs`
- `src/Snugshelf.Server/Views/Routes/Other/SettingsHomeViewRoute.cs`
- `src/Snugshelf.Server/Views/Root/RootViewRoute.cs`
- `tests/Snugshelf.ArchitectureTests/ItemKindNames*`
- `src/Snugshelf.Server/Views/Enrichment/ItemEnrichers.cs`
- `src/Snugshelf.Server/Api/IptvEndpoints.cs`
- `src/Snugshelf.Server/Addons/Hosting/AddonServiceProviderFactory.cs`
- `src/Snugshelf.Server/Api/SearchReader.cs`
- `tests/Snugshelf.Server.Tests/Views/Enrichment/EnrichmentRig.cs`
- `tests/Snugshelf.Metadata.Tests/TestKinds.cs`
- `tests/Snugshelf.Streaming.Tests/TestKinds.cs`
- `src/Snugshelf.Data/Cleanup/KeepExportPart.cs`

Shared (bottleneck) files, change sparingly:
- `docs/ROADMAP.md`
- `CLAUDE.md`
- `src/Snugshelf.Core/CLAUDE.md`
- `src/Snugshelf.Data/CLAUDE.md`
- `src/Snugshelf.Server/Views/CLAUDE.md`
- `src/Snugshelf.Metadata/CLAUDE.md`
- `src/Snugshelf.Metadata/Items/CLAUDE.md`
- `src/Snugshelf.Streaming/CLAUDE.md`
- `src/Snugshelf.Streaming/LiveTv/Schedule/CLAUDE.md`
- `src/Snugshelf.Import/CLAUDE.md`
- `src/Snugshelf.Cleanup/Rules/CLAUDE.md`
- `src/Snugshelf.Server/Api/CLAUDE.md`
- `docs/README.md`
- `src/Snugshelf.Scanning/CLAUDE.md`
- `src/Snugshelf.Server/Views/Enrichment/CLAUDE.md`
- `docs/plans/2026-12-17-m8-neutral-item-kinds.md`
- `docs/workpackages/2026-12-17-m8-neutral-item-kinds.md`

Changes migrations: only one claimed plan with migrations at a time.

## Spike result

Spike of 2026-12-17 in a throwaway worktree. Its code is not merged. The tests ran on both providers, with Postgres
18 through Testcontainers on the Docker host, and all were green. The struct was a `readonly record struct` with
`[JsonConverter]`, static readonly values and `ValueConverter<ItemKind,string>(k => k.Value, s => FromStored(s))`.

- **LINQ translation: yes, on both providers, without client evaluation.**
  - `==` translates to `"Kind" = @p`.
  - `Contains` over an array, `IReadOnlyList` or `List`:
    - Postgres: `"Kind" = ANY (@p)` with an array parameter, and the element converter works without a custom
      mapping;
    - SQLite: EF 10's default of one parameter per element (`IN (@p1, @p2)`);
    - an empty list gives `= ANY` on Postgres and `WHERE 0` on SQLite.
  - `OrderBy` orders ordinally by the stored string, as today, because the column already holds text.
  - `GroupBy` returns the struct as key.
  - `!=` against a static readonly value is inlined as a constant.
- **Model diff: empty** (`IMigrationsModelDiffer`, both providers) between the enum with `HasConversion<string>()`, a
  plain string and the struct with a converter, all at `HasMaxLength(32)`.
  - Column types and index names are unchanged.
  - The real `tools/add-migration.sh` run comes in T5, and its snapshot must show no schema change.
  - A collection of kinds as a column would work with `PrimitiveCollection(...).ElementType(...HasConversion)`; the
    plan needs none.
- **JSON: yes.** The type-level `[JsonConverter]` writes `{"kind":"movie"}` with web defaults and wins over a global
  `JsonStringEnumConverter`. Unknown stored values round-trip.
- **OpenAPI: yes, with a transformer.** Microsoft.AspNetCore.OpenApi 10 emits an empty component for the struct.
  Needed in `SnugshelfHost.cs`:
  1. `CreateSchemaReferenceId` maps `ItemKind` and `Nullable<ItemKind>` to `"ItemKind"`;
  2. a schema transformer for `ItemKind` (unwrapping `Nullable<>`) clears type, format and pattern and sets
     `Enum = IItemKinds.All`;
  3. for arrays of `ItemKind`, set `Items = new OpenApiSchema()` and let a document transformer replace the inline
     enum by `OpenApiSchemaReference("ItemKind")`. Today's API has no such array, so this only guards future DTOs.

  The result was exactly `"ItemKind": {"enum": [...]}` without `type`, as in today's `docs/api/openapi.json`.
- Calling `AddOpenApi` from a test project needs
  `<InterceptorsNamespaces>$(InterceptorsNamespaces);Microsoft.AspNetCore.OpenApi.Generated</InterceptorsNamespaces>`.
  This matters only when a test builds its own OpenAPI host; the real host already has it.

## Tasks

The binding text for every task is the work package (Goal decisions 1 to 7, Scope 1 to 9).

Common rules for every agent:
- follow the repo's root `CLAUDE.md`, `src/CLAUDE.md` and `tests/CLAUDE.md`;
- stay inside the owned files;
- working commits are allowed; never touch `main`, never push;
- limit build and test parallelism to 4 (`-m:4`, and the IntegrationTests thread limit the repo uses); three agents
  share the 80 % cap of the machine's cores (read them, never assume a number);
- run Docker only when `docker info --format '{{.Name}}'` prints `docker-host`;
- end with your own `VERIFY_LEVEL=quick node .claude/verify.js` AND `dotnet test --project
  tests/Snugshelf.IntegrationTests` filtered to the test classes named in your Verify (quick skips IntegrationTests);
- stop every background shell before the final report;
- IntegrationTests runs of parallel agents share the Docker host: take the lock
  `lockf -k /tmp/snugshelf-integration.lock dotnet test ...` so only one runs at a time;
- a change of `docs/api/openapi.json` or `web/src/api/schema.gen.ts` outside the task that owns them (T4 in wave 2,
  T5 in wave 3) is a stop-and-report (debug builds rewrite the file; revert it before committing);
- end with a grep gate: `grep -rnw "ItemKind\.\(Movie\|Show\|Season\|Episode\|Clip\)" <owned src files>` (word match, so
  `ImportItemKind.Movie` does not count) and
  `grep -rn "LibraryTypeNames\.\(Movies\|Shows\|Clips\)" <owned src files>` return nothing (the video module and
  `Views/Kinds/Video/` excepted); report the output;
- report every test whose expectation you had to change, with the reason. Without an entry in "Changed
  expectations" below, a failing test means the code is wrong.

**Order:** the enum stays until every feature decides by role. T1 adds roles, flags, the registry and the shared
signatures over the existing enum. T2 to T4 move their areas to roles in parallel. T5 swaps the type, migrates and adds
the architecture test. T6 proves the role behaviour with test library types and writes the docs. Constant patterns over
the enum stay valid until T5, which rewrites the few that remain in the video code to comparisons with `VideoKinds`.

### T1: Roles, registry and shared signatures over the enum
- Goal: `IItemKinds` with roles, flags, content kind and library type capabilities exists and is filled by the video
  handlers. Every shared helper that several later tasks call has its final signature.
- Owns:
  - core and data: `src/Snugshelf.Core/Items/Kinds/**`, `src/Snugshelf.Core/Libraries/ILibraryTypeHandler.cs`,
    `src/Snugshelf.Data/Items/Kinds/**`;
  - shared helpers: `src/Snugshelf.Data/Items/UserStates.cs` (signature only),
    `src/Snugshelf.Data/LiveTv/ClipQueries.cs` (signature only), `src/Snugshelf.Scanning/Clips/ClipTagService.cs`
    (call sites only);
  - video module and host: `src/Snugshelf.LibraryTypes.Video/**`, `src/Snugshelf.Server/SnugshelfHost.cs` (DI only);
  - tests: `tests/Snugshelf.IntegrationTests/Database/TestHost.cs`, `tests/Snugshelf.Core.Tests/Items/Kinds/**`,
    `tests/Snugshelf.LibraryTypes.Video.Tests/**`, `tests/Snugshelf.IntegrationTests/Kinds/RegistryStartTests.cs`;
  - docs: `docs/OPEN_QUESTIONS.md`, `docs/features/ADDONS.md`.
  - `src/Snugshelf.Metadata/MetadataSettings.cs` (constructor takes `IItemKinds`, body unchanged) and
    `tests/Snugshelf.Metadata.Tests/MetadataSettingsTests.cs`;
  - `src/Snugshelf.Metadata/Items/ItemService.cs` (the primary constructor gets `IItemKinds kinds`, and the call
    sites of `UserStates`), `src/Snugshelf.Metadata/Home/RecentlyAddedHub.cs` (signature of `VisibleLibrariesAsync`
    takes `IItemKinds`), `src/Snugshelf.Server/Views/Engine/LibraryPages.cs` (`Has(string, IItemKinds)`);
  - callers of the changed signatures, for the call-site change only: `FeaturedHub.cs`, `SurpriseService.cs`,
    `src/Snugshelf.Server/Users/UserAdminService.cs`, `src/Snugshelf.Server/Views/Routes/Other/SettingsHomeViewRoute.cs`,
    `src/Snugshelf.Server/Views/Root/RootViewRoute.cs`, `src/Snugshelf.Server/Views/Engine/BuilderRoutes.cs`, and any
    other caller the compiler names (listed in the report).
- Depends on: none
- Verify: quick verify green; `tests/Snugshelf.Core.Tests` kinds tests green; IntegrationTests filtered to
  `*Kinds*`, `*ItemState*`, `*Clip*` green.
- Brief:
  1. **D165 first.** Write a row in `docs/OPEN_QUESTIONS.md` after D164 with:
     - decisions 1 to 7 of the work package;
     - the stored vocabularies mapping (Scope 6);
     - the open points for the extension point plan: registration through the contract, the reaction to enable and
       disable, how first-party kinds reach the OpenAPI export.

     Amend ADDONS.md 2.2: the `ItemKind` row loses "the core knows only the roles container and playable" and gets
     roles, flags and content kind with a reference to D165; the `LibraryTypeNames` row gets "gates are capability
     checks over the type's kinds (D165)". Amend section 3 (the namespacing sentence, lines 137-140): item kinds are not namespaced, a duplicate is a
     start error while only built-in handlers exist (D165). Amend the 6.3
     `ItemKind` row the same way.
  2. **Types in `src/Snugshelf.Core/Items/Kinds/`:**
     - `enum ItemKindRole { Standalone, Series, SeriesGroup, SeriesEntry }` with helpers `IsPlayable`, `IsContainer`
       and `IsTopLevel`;
     - `[Flags] enum ItemKindFlags { None = 0, Progress = 1, Listed = 2, FillerCapable = 4 }`;
     - `enum ContentKind { Movie, Series }`;
     - `sealed record ItemKindDescriptor(ItemKind Kind, ItemKindRole Role, ItemKindFlags Flags, ContentKind?
       ContentKind)`;
     - `IItemKinds` with these members: `Describe(ItemKind) -> ItemKindDescriptor?`, `RoleOf(ItemKind) ->
       ItemKindRole?`, `Has(ItemKind, ItemKindFlags)`, `WithRole(params ItemKindRole[])`, `WithFlag(ItemKindFlags)`,
       `WithContent(ContentKind)`, `Playable`, `Containers`, `TopLevel` (each an `IReadOnlyList<ItemKind>` for EF
       parameter lists), `All`, `ForLibraryType(string) -> IReadOnlyList<ItemKindDescriptor>`,
       `LibraryTypesWith(ItemKindRole)`, `LibraryTypesWith(ItemKindFlags)` (each an `IReadOnlyList<string>`).

     `ItemKind` here is still the enum.
  3. **Registry.** `ILibraryTypeHandler.Kinds` (`IReadOnlyList<ItemKindDescriptor>`, default empty). Build the
     registry in `src/Snugshelf.Data/Items/Kinds/ItemKindRegistry.cs`:
     - it is a singleton built from `IEnumerable<ILibraryTypeHandler>`;
     - a name with two different descriptors throws `InvalidOperationException` naming both library types;
     - the same descriptor twice is fine;
     - `All` order: kinds with `Listed` first, then those without. Within each, by role (Standalone, Series,
       SeriesGroup, SeriesEntry), then by ordinal name. For video this is `movie, show, season, episode, clip`, today's
       OpenAPI enum order. Document it: it is the OpenAPI enum order from T5.

     Register `IItemKinds` in `SnugshelfHost.cs` next to the module registrations and resolve it once during start
     (before the start steps), so a conflict fails the start rather than the first request. Test it through `TestHost`
     with two conflicting extra handlers.
  4. **Video descriptors** per work package decision 2 in the three handlers, using the enum values.
  5. **Shared signatures.**
     - `UserStates` static helpers, `ClipQueries.Matching`, `RecentlyAddedHub.VisibleLibrariesAsync` and
       `LibraryPages.Has` take an `IItemKinds` parameter; the `MetadataSettings` validator and `ItemService` take
       `IItemKinds` by constructor. Bodies stay as they are.
       Update every call site (`ItemService.cs`, `ClipTagService.cs`, and any other the compiler names; list them in
       the report).
     - Add a `TestHost` option `ExtraLibraryTypes` (handlers registered in addition). T6 uses it.
  6. **Tests** (Core.Tests): registry from two handlers; the conflict throws with both names; the duplicate is
     accepted; `Describe` of a kind no handler registers is null; `All` order for the video descriptors is
     `Movie, Show, Season, Episode, Clip`; the library type capability lookups for movies/shows/clips/youtube.
  7. **Spike evidence.** Apply the evidence in "Spike result" (collection type for `Contains`, transformer shape)
     where T1 builds lists for EF.

### T2: Streaming, playback, item state and Live TV by role
- Goal: playback, progress, item state, hubs, trickplay and Live TV decide by role, flag and capability only.
- Owns:
  - streaming: `src/Snugshelf.Streaming/Progress/**`, `src/Snugshelf.Streaming/Playback/DecideFlow.cs`,
    `src/Snugshelf.Streaming/Trickplay/**`, `src/Snugshelf.Streaming/LiveTv/Schedule/**`,
    `src/Snugshelf.Streaming/LiveTv/Stitch/ChannelProgramItems.cs`;
  - data and metadata: `src/Snugshelf.Data/Items/UserItemStateService.cs`, `src/Snugshelf.Data/Items/UserStates.cs`
    (bodies), `src/Snugshelf.Data/LiveTv/ClipQueries.cs` (bodies),
    `src/Snugshelf.Metadata/Items/ItemService.PlayTarget.cs`;
  - host: `src/Snugshelf.Server/Api/PlaybackEndpoints.cs`, `src/Snugshelf.Server/Api/ActivityEndpoints.cs`,
    `src/Snugshelf.Server/Iptv/IptvGuideReader.cs`;
  - test harnesses: `tests/Snugshelf.Streaming.Tests/LiveTv/Fillers/FillerKit.cs`,
    `tests/Snugshelf.Streaming.Tests/LiveTv/Sequencer/ScheduleHarness.cs`,
    `tests/Snugshelf.IntegrationTests/LiveTv/Schedule/RatingTests.cs` (only as listed under "Changed expectations").
- Depends on: T1
- Verify: quick verify green; IntegrationTests filtered to `*Playback*`, `*LiveTv*`, `*Iptv*`, `*ItemState*`,
  `*PlayTarget*`, `*Progress*`, `*Trickplay*` green.
- Brief:
  - Inject `IItemKinds` by constructor and replace every `ItemKind.<Name>` decision in the owned files.
    `ItemService.PlayTarget.cs` uses the `kinds` parameter T1 added to the `ItemService` primary constructor.
  - Playable = role `IsPlayable`. Progress, continue watching, trickplay and item state writes need flag `Progress`
    (`UserItemStateService` answers 404 `item.not_found` without it, as today for clips).
  - Play target and next up order by group number then entry number; specials = group 0.
  - Per-show playback prefs = role `Series`; the series of an entry = walking up to role `Series`.
  - The watched cascade marks `SeriesEntry` descendants of a `Series` or `SeriesGroup`.
  - Live TV:
    - `ScheduleSourceKind` maps per work package Scope 6 (Playlist = playable with `Progress`);
    - `KindFits` and the rating calculator use roles;
    - filler libraries (`ChannelRatingCalculator.cs:192,423`, `FillerPresetService.cs:288`) = library types from
      `LibraryTypesWith(FillerCapable)`;
    - multi-part units use `SeriesEntry` with the end number in `ExtraJson`;
    - guide titles come from series title and numbers;
    - fillers = flag `FillerCapable`.
  - `ActivityEndpoints` fills series title and numbers by role.
  - Items of a kind without descriptor are never playable, scheduled or counted.
  - Do not change public signatures of owned files that T3 or T4 call; if one must change, stop and report.

### T3: Metadata, home, search, social, sync, library and views by role
- Goal: the metadata module (except the play target), item API mapping, home, search, social, library service and the
  host views decide by role, flag, content kind and capability only.
- Owns:
  - modules: `src/Snugshelf.Metadata/**` except `Items/ItemService.PlayTarget.cs`,
    `src/Snugshelf.Data/Social/RecommendationService.cs`, `src/Snugshelf.Data/Social/ReviewService.cs`,
    `src/Snugshelf.Integrations/Requests/RequestViews.cs`;
  - host: `src/Snugshelf.Server/Api/ItemEndpoints.cs`, `src/Snugshelf.Server/Addons/Hosting/AddonItemQuery.cs`,
    `src/Snugshelf.Server/Search/ItemSearch.cs`, `src/Snugshelf.Server/Libraries/LibraryService.cs`,
    `src/Snugshelf.Server/Views/Engine/**`, `src/Snugshelf.Server/Views/Kinds/Library/**`,
    `src/Snugshelf.Server/Views/Kinds/Video/**`, `src/Snugshelf.Server/Views/Routes/Browse/SearchViewRoute.cs`,
    `src/Snugshelf.Server/Views/Routes/Browse/DiscoverRows.cs`, `src/Snugshelf.Server/Views/Enrichment/ItemEnrichers.cs`;
  - tests: `tests/Snugshelf.IntegrationTests/Kinds/KindQueryTests.cs`.
- Depends on: T1
- Verify: quick verify green; IntegrationTests filtered to `*Metadata*`, `*Home*`, `*Search*`, `*Items*`, `*Sync*`,
  `*Social*`, `*Similar*`, `*Surprise*`, `*Playlists*`, `*Notifications*`, `*Browse*`, `*Views*`, `*Libraries*`,
  `*Admin*` green.
- Brief:
  - Same rules as T2.
  - Top level = `TopLevel` with `Listed`. Lists, delta sync and `ItemService.Sync` keep only kinds with `Listed`.
    "Owner" = topmost ancestor. Delta sync marks container ancestors.
  - `getItem`, children and search leave out kinds without descriptor (`getItem` -> 404 `item.not_found`).
  - The TMDB movie/tv dispatch, `DiscoverKind` mapping (`RecommendationService.cs:317`, `EpisodeNotifiers.cs:31`) and
    similar titles use `ContentKind` (`WithContent`).
  - Metadata match and refresh skip kinds without content kind that are `Standalone` (today: clips;
    `ItemService.cs:546`, `MetadataRefresher.cs:106,138`).
  - Season twins and episode merge in reactivation use `SeriesGroup`/`SeriesEntry`.
  - The clip default age rating = `FillerCapable` without content kind (also `LibraryService.cs:206`).
  - Air-check notifications walk `Series` -> `SeriesGroup` -> `SeriesEntry`; `SeriesStatus` only for `Series`.
  - Theme kind: `Series` role -> series, content kind `Movie` -> movie.
  - Playlists expand containers into `SeriesEntry` descendants and refuse kinds without `Listed`.
  - Capability gates:
    - `MetadataSettings.cs:85` = the type has a `Series` kind;
    - `RecentlyAddedHub.cs:47`, `CollectionService.cs:206` = the type has a `Listed` kind;
    - `LibraryPages.cs:12` = the type has pages unless it registers kinds and none of them is `Listed` (YouTube
      registers none and keeps its pages; clips register only a non-`Listed` kind and have none);
    - `ShelfLibraryViewBuilder.cs:56` = `Listed` top-level kinds;
    - `ShelfLibraryViewBuilder.cs:83` `TopKind` and `DiscoverRows.cs:25` = the type's top-level `Listed` kind and its
      content kind.
  - `Enum.Parse` in `ShelfLibraryViewBuilder.cs:171` goes away.
  - The video builders under `Views/Kinds/Video/` keep naming video kinds; they are the video type's own code. The
    caption "S1E2" uses numbers by role. `DefaultItemViewBuilder` decides play and children by role.
  - `ItemEndpoints` lower-cases `kind` (today `kind=Movie` is accepted case-insensitively), parses it and checks it
    against `IItemKinds.All`; an unknown value answers 400 `item.field_invalid` as today (`MetadataTests.cs:273`).
  - `AddonItemQuery` maps through the registry.
  - `ItemEnrichers.cs:36,63-68` decides the `ItemCard` subtitle and the episode code from the `kind` string in the
    JSON entry: resolve the role through `IItemKinds` (entry role `SeriesEntry` -> episode code; `Standalone` with
    content kind -> year and runtime; `Series` -> year; `Standalone` with `FillerCapable` -> duration). The produced
    texts stay the same for video (existing enrichment tests unchanged).
  - Write `KindQueryTests`: `listItems?kind=movie` and `?kind=Movie` return the same ids; `?kind=nope` answers 400
    `item.field_invalid`.

### T4: Import, cleanup and scanning by role
- Goal: import uses its own vocabulary mapped to roles; cleanup and the scanner decide by role, flag and capability.
- Owns:
  - core and data: `src/Snugshelf.Core/Entities/Import.cs`, `src/Snugshelf.Core/Import/**`,
    `src/Snugshelf.Data/Configurations/ImportConfigurations.cs`;
  - modules: `src/Snugshelf.Import/**`, `src/Snugshelf.Cleanup/**`, `src/Snugshelf.Scanning/LibraryScanner.cs`;
  - tests and docs: `tests/Snugshelf.Import.Tests/**`, `tests/Snugshelf.Cleanup.Tests/**`,
    `tests/Snugshelf.IntegrationTests/Import/**` (only the hash and export tests below), `docs/features/IMPORT.md`;
  - API document in wave 2: `docs/api/openapi.json`, `web/src/api/schema.gen.ts` (the `ImportItemKind` schema only,
    through `tools/export-openapi.sh` and `npm run api:generate`).
- Depends on: T1
- Verify: quick verify green; IntegrationTests filtered to `*Import*`, `*Cleanup*`, `*Scan*`, `*Purge*` green;
  `tools/check-migrations.sh` green (no pending model change from the import enum).
- Brief:
  - Same rules as T2.
  - **Before any change,** add the golden-hash test in `tests/Snugshelf.Import.Tests/SourceSnapshotTests.cs`: compute
    `IdentityHash()` for a movie, a show and an episode snapshot with the current code and assert those literal values.
    It must stay green through the whole plan.
  - Introduce `ImportItemKind { Movie, Show, Season, Episode }` in `src/Snugshelf.Core/Import/` for
    `ImportSourceItem.Kind`, `SourceLibrary.Kind`, the source contracts, `SourceSnapshot` and the three source DTOs
    in `ImportViews.cs` (`SourceLibraryView`, `ImportRunUnmatchedItem`, `ImportSourceItemView`). `UserExportItem.Kind`
    stays `ItemKind?`: it carries the matched item's kind, and for a source-only entry the import value mapped to the
    same string (`movie`, `show`, `season`, `episode`).
    - Mapping to roles: `Movie` = `Standalone` with content kind `Movie` (so clips are never match targets), `Show` =
      `Series`, `Season` = `SeriesGroup`, `Episode` = `SeriesEntry`. Write it into IMPORT.md.
    - The EF config keeps string storage with the same names, so no migration is needed.
    - OpenAPI names the schema `ImportItemKind`; its values stay camelCase as today.
    - The matcher, rematch (`PartEpisodeRule`), runs, history sync, watchlist applier, playlist importer and user
      export map `ImportItemKind` to roles and find targets by role, external ids and numbering.
    - The export writes the matched item's kind, and the import value for source-only entries, as today.
    - Add a `UserExportTests`-style case with an unmatched source item if none exists (in your owned
      `tests/Snugshelf.IntegrationTests/Import/` folder).
  - Add the upgrade test: a `Manual` source item stored with today's hash is not "source changed" after the change.
  - Cleanup:
    - `CleanupRuleService.cs:305-310`: no deletion rules for types without a `Listed` kind; scope Movie needs a type
      with a `Standalone` `Listed` kind; Show/Season/Episode need a type with a `Series` kind;
    - `KindsFor(CleanupScope)` maps per Scope 6;
    - numbering by role;
    - the *arr unmonitor kind from content kind and role;
    - `CleanupRunner.ScopesAsync` skips kinds without descriptor (never `_ => Movie`).
  - Scanner:
    - the child dedup key stays;
    - movie-only reporting = content kind `Movie`;
    - the clip tag pass (`LibraryScanner.cs:978`) = the type has a `FillerCapable` kind;
    - items of a kind without descriptor are skipped, without failing the scan.
  - `ImportSourceService.cs:516-518`: the clips refusal becomes "import targets need a type with a `Listed` kind";
    the YouTube branch (`LibraryTypeNames.YouTube`) stays untouched with its own message (YouTube code moves with its
    addon), so both messages stay as today.
  - Update `docs/features/IMPORT.md` (`ImportItemKind`, the hash input unchanged).

### T5: Type swap, migration, OpenAPI and architecture test
- Goal: `ItemKind` is a string value type, the stored values are lowercase, the API values are unchanged, and no core
  file names a video kind or type.
- Owns:
  - core and data: `src/Snugshelf.Core/Entities/Item.cs`, `src/Snugshelf.Core/Entities/ItemKind.cs` (new),
    `src/Snugshelf.Data/Configurations/LibraryConfigurations.cs`, `src/Snugshelf.Data.Postgres/Migrations/**`,
    `src/Snugshelf.Data.Sqlite/Migrations/**`;
  - host and API: `src/Snugshelf.Server/SnugshelfHost.cs` (JSON and OpenAPI), `docs/api/openapi.json`,
    `web/src/api/schema.gen.ts`;
  - tests: `tests/Snugshelf.ArchitectureTests/ItemKindNames.cs` (with its fixture text),
    `tests/Snugshelf.IntegrationTests/Kinds/**`
    (persistence and migration tests), plus every remaining file the swap breaks (mechanical edits only; listed in the
    report);
  - docs: `docs/features/DATA_MODEL.md`.
- Depends on: T2, T3, T4
- Verify: quick verify green; IntegrationTests filtered to `*Kinds*` green; `tools/check-migrations.sh` green;
  `tools/export-openapi.sh` shows no diff after T4's commit; `cd web && npm run api:check` green;
  `node tools/ci/openapi-breaking.mjs` (or the repo's breaking check script, see `tools/CLAUDE.md`) reports nothing
  breaking against `main`.
- Brief (main session in the plan worktree after the wave 2 merge):
  1. Replace the enum with `[JsonConverter(typeof(ItemKindJsonConverter))] public readonly record struct
     ItemKind(string Value)` in namespace `Snugshelf.Core.Entities`:
     - `ItemKind.Parse`/`TryParse` check the name rule (API input, registration);
     - `ItemKind.FromStored(string)` does not check (EF, JSON read);
     - `ToString()` returns `Value`;
     - the JSON converter reads any non-empty string and writes `Value`.

     `Item.Kind` becomes `required`. Grep `new Item` in src and tests and set `Kind` where the default `Movie` was
     relied on.
  2. `VideoKinds` in `src/Snugshelf.LibraryTypes.Video/` (static readonly values plus `All`). Rewrite the remaining
     constant patterns, switch arms and default parameters in the video module and `Views/Kinds/Video/` to
     comparisons. Tests use `VideoKinds` where the project references the video module. Unit test projects that do not
     (Cleanup, Streaming, Metadata, Import tests) use a local `TestKinds` helper (`ItemKind.Parse("movie")`); add no
     project references.
  3. EF: value converter `k => k.Value`, `s => ItemKind.FromStored(s)`, same max length. Apply the spike evidence for
     `Contains`.
  4. Migration: `tools/add-migration.sh NeutralItemKinds`. The model diff must be empty (spike); add
     `migrationBuilder.Sql` with plain `UPDATE "Item" SET "Kind" = 'movie' WHERE "Kind" = 'Movie'` per value in `Up`
     (the table is `Item`) and the inverse in `Down`, quoting per provider as existing migrations do.
  5. Tests in `tests/Snugshelf.IntegrationTests/Kinds/`:
     - the translation tests (equality, `Contains`, ordering, grouping, `ToQueryString()` and execution) on both
       providers;
     - the upgrade test with `TestDatabase.CreateEmptyAsync` and `OldSchemaRows.InsertAsync` (never `SaveChanges`):
       old PascalCase values -> lowercase, `Down` -> exact PascalCase;
     - the JSON round trip of an `ItemCard` and an `ItemView` with the host options and with plain
       `JsonSerializerDefaults.Web` keeps `"kind":"movie"`.
  6. OpenAPI: a schema transformer in `SnugshelfHost.cs` (shape from the spike) emits the component `ItemKind` as
     `{ "enum": IItemKinds.All }`. Run `tools/export-openapi.sh` and `npm run api:generate`. The diff of
     `docs/api/openapi.json` against the plan branch after T4 must be empty (T4 already committed the
     `ImportItemKind` change); any diff is a stop-and-report.
  7. `ItemKindNames` in `tests/Snugshelf.ArchitectureTests`, a source scan (deterministic, no IL):
     - files: every `*.cs` below `src/` except `Migrations/`, `src/Snugshelf.LibraryTypes.Video/` and
       `src/Snugshelf.Server/Views/Kinds/Video/`;
     - forbidden patterns: `LibraryTypeNames\.(Movies|Shows|Clips)\b`, `VideoKinds`,
       `ItemKind\.(Parse|TryParse|FromStored)\("(movie|show|season|episode|clip)"`, and
       `new ItemKind\("(movie|show|season|episode|clip)"`;
     - why a source scan: `LibraryTypeNames` members are `const` and inline as plain strings, and an IL `ldstr` scan
       would also hit unrelated strings such as section ids (`SearchViewRoute`, `EpisodeAirCheckJob`). `LibraryTypeNames`
       stays in core until the extension point plan;
     - the negative control: the scanner runs once over a fixture text in the test project that contains each
       pattern, and must report each one.

### T6: Role proof with test library types, docs and the full IntegrationTests run
- Goal: test library types prove the core decides by role only, unknown kinds are inert, and the docs describe the
  built state.
- Owns:
  - tests: `tests/Snugshelf.IntegrationTests/Kinds/**` (role and orphan tests);
  - docs: `docs/release/TESTPLAN.md`, `docs/features/VIEWS.md`, `docs/features/DATA_MODEL.md` (check),
    `docs/features/ADDONS.md` (check), the CLAUDE.md files listed under "Doc artifacts to update", `docs/ROADMAP.md`
    (tick).
- Depends on: T5
- Verify: IntegrationTests filtered to `*Kinds*` green, then the whole project `dotnet test --project
  tests/Snugshelf.IntegrationTests` green; quick verify green on the same tree.
- Brief (main session):
  1. `tests/Snugshelf.IntegrationTests/Kinds/TestLibraryTypes.cs`, registered through `TestHost` `ExtraLibraryTypes`:
     - `testfilms` registers `film` (Standalone, Progress|Listed, Movie);
     - `testserien` registers `serie` (Series, Listed, Series), `staffel` (SeriesGroup, Listed) and `folge`
       (SeriesEntry, Progress|Listed);
     - `testschnipsel` registers `schnipsel` (Standalone, FillerCapable).

     Each has a path parser of the shape of `MoviePathParser`, `ShowPathParser` and `ClipPathParser` (same folder
     conventions, own kind values).
  2. Role tests per work package AC 5, with concrete expected values on both providers. Seed through scans of
     generated files where the existing tests do, else through the data the existing harnesses use.
  3. Regression cases: a YouTube library still appears in the root navigation and `library/{id}` answers its view
     (capability rule of `LibraryPages`); a `schnipsel` is never an import match target (mapping `Movie` = `Standalone`
     with content kind `Movie`); a `folge` card has the episode code subtitle (`ItemEnrichers`).
  4. Orphan test per AC 6: insert an item with kind `orphan` through `OldSchemaRows`/raw insert in the test helper
     pattern, then assert each listed operation.
  5. Docs per "Doc artifacts to update". The TESTPLAN item contains the matrix old image / new image x old database /
     new database ("old image on a migrated database: not supported, restore the pre-upgrade backup; the start refuses
     the unknown migration") and is ticked only after the upgrade test ran green.
  6. Run the whole IntegrationTests project once on the final tree and record the result in the plan.

## Waves

- Wave 1: T1 (one agent in its own worktree from the plan branch).
- Wave 2: T2, T3, T4 (parallel agents with `isolation: worktree` from the plan branch; disjoint owned files; merged
  into the plan branch one after another; `plan-cli merge-check` and a quick verify after each).
- Wave 3: T5 (main session in the plan worktree).
- Wave 4: T6 (main session in the plan worktree).

## Changed expectations

Known before the start. Anything else a task changes must be added here with its reason before the merge.
- `tests/Snugshelf.IntegrationTests/Scanning/ScanTests.cs:131` orders kinds. Ordering of the value type is by string
  value, not enum order. The assertion switches to a set comparison; the set of kinds is unchanged.
- `tests/Snugshelf.Streaming.Tests/LiveTv/Fillers/FillerKit.cs` and `.../Sequencer/ScheduleHarness.cs` build engine
  input with kinds. They get the roles the engine now reads (mechanical, same scenarios).
- `tests/Snugshelf.IntegrationTests/LiveTv/ClipQueriesTests.cs` and `RatingTests.cs` (T1) pass an `IItemKinds` built
  from the video handlers or taken from the host to `ClipQueries.Matching`/`ClipsAsync`. The scenarios and expected
  values are unchanged.
- `tests/Snugshelf.IntegrationTests/LiveTv/Schedule/RatingTests.cs` builds rating input with kinds; it gets the
  roles the calculator reads (mechanical, same scenarios and expected ratings).
- `tests/Snugshelf.Metadata.Tests/MetadataSettingsTests.cs` constructs the validator, which now takes `IItemKinds`
  (constructor change, same cases).
- Tests asserting stored kind strings in the database (`ImportSchemaTests`, migration tests) read lowercase
  `Item.Kind` after T5. `ImportSourceItem.Kind` is unchanged.
- `ItemKindRegistryTests` (Core.Tests) and `RegistryStartTests` (IntegrationTests) assert the conflict message, which
  names the kind by its value: `'movie'` instead of `'Movie'` (T5, the enum name no longer exists).
- `ScanTests.Changed_missing_removed_after_grace_and_reactivated` compares the removed and the reactivated kinds as sets
  (both assertions, lines 116 and 132; T5, the value type orders by name).

## Deviations during execution

- T1 (2026-12-17):
  - `ItemKindRegistry` lives in `src/Snugshelf.Core/Items/Kinds/`, not in `src/Snugshelf.Data/Items/Kinds/`. It has
    no infrastructure dependency, and its unit tests belong in `Snugshelf.Core.Tests`, which references only Core.
  - The video descriptors are `VideoKindDescriptors` in the video module; `VideoKinds` comes with T5.
  - The `ClipQueries.Matching` signature cascades into T2's area: `ChannelRatingCalculator` (constructor and the static
    `ClipsAsync`) and the `ChannelScheduleBuilder` constructor take `IItemKinds`. T2 starts from these signatures.
- T2 (2026-12-17):
  - Item state writes are allowed for kinds with flag `Progress` or a container role (`Series`, `SeriesGroup`), not
    `Progress` alone: shows and seasons accept favorite, rating and the watched cascade today. Clips and unknown kinds
    answer 404.
  - Multi-part units keep today's title-marker logic, gated by role `SeriesEntry`; reading `IndexNumberEnd` would be a
    behaviour change and is not part of this plan.
  - `SourceItem` keeps `Kind` next to the new `Role`, so `FillerCondition.KindChange` stays exact.
  - Play target of a kind without descriptor answers 404 `item.not_found` (decision 7; before: 409).
  - `src/Snugshelf.Server/Api/IptvEndpoints.cs` (the only caller of `IptvGuideReader.ReadAsync`) passes `IItemKinds`;
    added to the claims.

- T4 (2026-12-17):
  - `UserExporter` writes a source-only entry through `ImportItemKind.ExportKind()` (`Enum.Parse<ItemKind>`); T5 swaps
    this line to the value type.
  - The cleanup scope error text reads "needs libraries with standalone titles/series"; the problem code is unchanged.
  - A cleanup candidate whose kind maps to no scope is skipped, never mapped to Movie.
  - Test code outside the T4 list built source items with the import vocabulary (`RematchBenchmark.cs`, the import
    harnesses, `DeleteViaArrUnitTests.cs`); values and assertions unchanged.

- T3 (2026-12-17):
  - The catalogue mapping `CatalogueKinds` (content kind to `DiscoverKind`) sits at the end of
    `src/Snugshelf.Data/Social/RecommendationService.cs`; T5 moves it to `src/Snugshelf.Core/Items/Kinds/`.
  - `RecentlyAddedHub` excludes YouTube through the `Listed` rule (YouTube registers no kinds), not by type name.
  - The search view puts every non-`Standalone` listed result under "shows", as `!= Movie` did.
  - Call-site edits forced by new signatures, added to the claims: `Addons/Hosting/AddonServiceProviderFactory.cs`
    (passes `IItemKinds` to `AddonItemQuery`), `Api/SearchReader.cs`, `Server.Tests/Views/Enrichment/EnrichmentRig.cs`.

- T5 (2026-12-17):
  - `ItemKind` is a `readonly record struct` with a private constructor (`Value`, `Parse`/`TryParse` with the name rule,
    `FromStored` unchecked, ordinal `IComparable`), not a positional `ItemKind(string Value)`: a public constructor would
    bypass the name rule. The `new ItemKind("...")` pattern of `ItemKindNames` stays as a guard.
  - The registry also refuses a descriptor whose kind breaks the name rule (a handler could build one with `FromStored`).
  - `VideoKindDescriptors` stays and uses `VideoKinds`; `CatalogueKinds` moved to `src/Snugshelf.Core/Items/Kinds/CatalogueKinds.cs`.
  - `ItemEndpoints`/`AddonItemQuery` parse the `kind` value with `ItemKind.TryParse` and check it against the registry;
    `AddonItemQuery.KindName` is `kind.Value`.
  - OpenAPI: `CreateSchemaReferenceId` mapping and the schema transformer only. The array document transformer of the
    spike is not added: no DTO has an `ItemKind` array, so it could not be tested.
  - Outputs that wrote the enum name now write the lowercase kind: the `keeps` part of the user export
    (`Data/Cleanup/KeepExportPart.cs`, `kind` was `Movie`, now `movie`, no reader and no test of the old value) and the
    texts of `DeleteViaArrAction` ("does not fit a movie"). Not changed by code edits, a consequence of `ToString()`.
  - The unit test projects without a video reference got a `TestKinds` helper: `Cleanup.Tests/TestKinds.cs`,
    `Core.Tests/Items/Kinds/TestKinds.cs`, `Metadata.Tests/TestKinds.cs`, `Streaming.Tests/TestKinds.cs` (added to the claims).
- T6 (2026-12-17):
  - Test types in `tests/Snugshelf.IntegrationTests/Kinds/TestLibraryTypes.cs` wrap `MoviesHandler`, `ShowsHandler` and
    `ClipsHandler` for the path conventions and rename the parsed kinds, instead of three own path parsers. Rigs that
    only take a service callback (`ScheduleRig`, `ImportHarness`, `ViewScene`) get them through `AddTo(services)`.
  - Role tests: `RoleProgressTests`, `RoleBrowseTests`, `RoleCleanupTests`, `RoleLiveTvTests`, `RoleImportTests`,
    `RoleScanTests` (own `KindsScanHost`), orphan test `OrphanKindTests` (rows through `OldSchemaRows`).
  - Built behaviour the tests pin, the same for video kinds: `GET /items` without `kind` lists every `listed` kind
    flat (not only top level); the Live TV multi-part case uses Shuffle with `KeepMultiPartTogether`, because in
    Chronological + Flood a pre-roll sits between the two parts.
  - TESTPLAN section 30 items stay open until the origin/main pipeline of the merge commit (TESTPLAN rule: only a
    pipeline of the named commit counts); the local upgrade test ran green.
  - Full run on the final code tree (`ec967b0`, docs-only commits after it): `dotnet test --project
    tests/Snugshelf.IntegrationTests` against a `postgres:18` container on the Docker host and SQLite: 3,365 total,
    3,323 passed, 0 failed, 42 skipped (38 benchmarks, 4 text subtitle cases that skip without an ffmpeg with libass), 9 min 7 s. `VERIFY_LEVEL=quick` green on the
    same tree.
  - Not checked locally: `openapi:breaking` (CI only, oasdiff); its work package criterion stays open.
- Audit fixes (2026-12-18):
  - Work package criterion "API values are unchanged" proven locally: `Import/ImportKindValuesTests` (real Plex handler
    against the Plex fake, and the fake source for `season`/`show` items) asserts the exact `kind` strings of
    `SourceLibraryView`, `ImportRunUnmatchedItem` and `ImportSourceItemView`; `KindJsonTests` adds `season`, `episode`
    and `clip` for `GET /items/{id}` and `/children`. `tools/ci/openapi-breaking.mjs` ran against `main` with oasdiff
    1.43.0 in a container: no breaking change (only info: `clip` leaves the four import DTO enums). The CI job
    `openapi:breaking` confirms it after the push.

- Developer decision (2026-12-18): the `keeps` part of the user export writes the lowercase kind (`"movie"`), the same
  value the API answers; `KeepExportPart` writes `Kind.Value`, covered by `KindJsonTests.Keeps_export_writes_the_lowercase_kind`.
  The `DeleteViaArr` error text reads "a movie".

## Tests to add

- `tests/Snugshelf.Core.Tests/Items/Kinds/` (T1, T5):
  - registry build, conflict, duplicate, unknown, `All` order, capability lookups;
  - `ItemKind` name rule: `movie` and `a-1` accepted; `Movie`, empty, 33 characters and `-a` refused by `Parse`;
    `FromStored("Movie")` accepted.
- `tests/Snugshelf.Import.Tests/SourceSnapshotTests.cs`: golden `IdentityHash` values (T4, before any change).
- `tests/Snugshelf.IntegrationTests/Import/`: a manual match stays "unchanged" across the plan; export of an unmatched
  source item (T4).
- `tests/Snugshelf.IntegrationTests/Kinds/` (T5, T6, both providers):
  - translation;
  - upgrade and `Down`;
  - JSON round trip of `ItemCard`/`ItemView`;
  - `kind` 400;
  - role tests;
  - orphan test.
- `tests/Snugshelf.ArchitectureTests/ItemKindNames.cs` with a violating fixture (T5).

## Doc artifacts to update

- `docs/OPEN_QUESTIONS.md` D165 and `docs/features/ADDONS.md` 2.2 (rows `ItemKind` and `LibraryTypeNames`),
  section 3 (the namespacing sentence: item kinds are not namespaced) and 6.3 (T1).
- `docs/features/IMPORT.md`: `ImportItemKind`, unchanged hash input (T4).
- `docs/features/DATA_MODEL.md`: `Item.Kind` lowercase registered kind, `ImportSourceItem.Kind` import vocabulary
  (T5).
- `docs/features/VIEWS.md`: default builders decide by role (T6).
- `docs/release/TESTPLAN.md`: upgrade item with the matrix. The English file is the source; the `_DE` snapshot stays
  (T6).
- CLAUDE.md files (T6):
  - `src/Snugshelf.Core/CLAUDE.md`: kind model, registry;
  - `src/Snugshelf.Data/CLAUDE.md`: registry, converter;
  - `src/Snugshelf.LibraryTypes.Video/CLAUDE.md`: `VideoKinds`, descriptors;
  - `src/Snugshelf.Metadata/Items/CLAUDE.md`: "Clips" by flag;
  - `src/Snugshelf.Streaming/LiveTv/Schedule/CLAUDE.md`: engine input by role;
  - `src/Snugshelf.Import/CLAUDE.md`: `ImportItemKind`, hash;
  - `src/Snugshelf.Cleanup/Rules/CLAUDE.md`: scopes by role, gates by capability;
  - `src/Snugshelf.Scanning/CLAUDE.md`: clip tag pass by `FillerCapable`, unknown kinds skipped;
  - `src/Snugshelf.Server/Views/Enrichment/CLAUDE.md`: card subtitles by role;
  - `src/Snugshelf.Server/Views/CLAUDE.md`: `CanBuild`, default builders by role;
  - `src/Snugshelf.Server/Api/CLAUDE.md`: state writes need `Progress`.
- `docs/README.md` only if `/developer-index check` reports a deviation.
- `docs/ROADMAP.md`: tick "Neutral item kinds" on the plan branch (T6).

## Verification steps

1. After each wave in the plan worktree:
   - `node "$CLAUDE_CONFIG_DIR/hooks/plan-cli.js" merge-check 2026-12-17-m8-neutral-item-kinds`;
   - `VERIFY_LEVEL=quick node .claude/verify.js`;
   - the IntegrationTests filters of the merged tasks (Docker context `docker-host`).

   All must be green.
2. After T5: `tools/check-migrations.sh` green; the `docs/api/openapi.json` diff limited to the AC; `cd web && npm run
   api:check` green.
3. After T6: the whole `dotnet test --project tests/Snugshelf.IntegrationTests` green on the final tree, and a quick
   verify on the same tree.
4. Audit with `plan-vs-implementation-auditor`, then `plan-cli merge` after the developer's OK of the commit text.
5. Qualified CI: no local full `verify.js`. After the developer's push the origin/main pipeline is watched (post-merge
   check). The migration goes live with that green `main` through `:edge` and can only be undone by a restore
   (release check).
