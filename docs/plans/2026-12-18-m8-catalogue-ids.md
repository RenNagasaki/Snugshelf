---
title: "M8 wave 2: catalogue ids"
status: active
roadmap: "Catalogue ids: catalogue ids (provider plus key, further ids such as tvdb as a map) for requests, wishes, recommendations and notifications, the title kind (`movie`, `show`) kept next to them, with the API on `catalogueId` (`tmdb:12345`, breaking, WebUI and `openapi.json` follow); `Person`, `Collection` (kind `provider`), `AddedAtSource` (`provider` plus the provider, in the API too), series status and match key neutral (ADDONS.md 6.3); migrations for both providers with the data carried over"
roadmap_reason: 
claims: [docs/ARCHITECTURE.md, docs/OPEN_QUESTIONS.md, docs/api/openapi.json, docs/features/ADDONS.md, docs/features/DATA_MODEL.md, docs/features/REQUESTS.md, docs/features/VIEWS.md, docs/release/TESTPLAN.md, src/Snugshelf.Cleanup/Rules/**, src/Snugshelf.Core/Catalogue/**, src/Snugshelf.Core/Entities/Import.cs, src/Snugshelf.Core/Entities/Item.cs, src/Snugshelf.Core/Entities/MediaRequest.cs, src/Snugshelf.Core/Entities/Metadata.cs, src/Snugshelf.Core/Entities/Notifications.cs, src/Snugshelf.Core/Entities/Social.cs, src/Snugshelf.Core/Entities/WatchlistWish.cs, src/Snugshelf.Core/Events/DomainEvents.cs, src/Snugshelf.Core/Import/ImportContracts.cs, src/Snugshelf.Core/Integrations/ArrOwnershipResolver.cs, src/Snugshelf.Core/Items/AddedAtRules.cs, src/Snugshelf.Core/Notifications/NotificationContracts.cs, src/Snugshelf.Core/Requests/**, src/Snugshelf.Data.Postgres/Migrations/**, src/Snugshelf.Data.Sqlite/Migrations/**, src/Snugshelf.Data/Configurations/LibraryConfigurations.cs, src/Snugshelf.Data/Configurations/MetadataConfigurations.cs, src/Snugshelf.Data/Configurations/PlaylistConfigurations.cs, src/Snugshelf.Data/Configurations/RequestConfigurations.cs, src/Snugshelf.Data/Configurations/SocialConfigurations.cs, src/Snugshelf.Data/Export/SocialExportParts.cs, src/Snugshelf.Data/Housekeeping/**, src/Snugshelf.Data/Libraries/LibraryRowsPurgeParticipant.cs, src/Snugshelf.Data/Notifications/**, src/Snugshelf.Data/Requests/**, src/Snugshelf.Data/Social/**, src/Snugshelf.Data/Users/SocialUserDeletionStep.cs, src/Snugshelf.Import/Plex/PlexMapping.cs, src/Snugshelf.Import/Plex/PlexTvApi.cs, src/Snugshelf.Import/Runs/ImportRunJob.cs, src/Snugshelf.Import/Watchlists/**, src/Snugshelf.Integrations/Arr/ArrRequestSender.cs, src/Snugshelf.Integrations/Requests/**, src/Snugshelf.Integrations/Sync/RequestSync*.cs, src/Snugshelf.Integrations/Sync/RequestSync.cs, src/Snugshelf.LibraryTypes.Video/MoviePathParser.cs, src/Snugshelf.LibraryTypes.Video/VideoNames.cs, src/Snugshelf.Metadata/Anime/**, src/Snugshelf.Metadata/Collections/**, src/Snugshelf.Metadata/Discover/**, src/Snugshelf.Metadata/Housekeeping/**, src/Snugshelf.Metadata/Images/CandidatePosters.cs, src/Snugshelf.Metadata/Items/**, src/Snugshelf.Metadata/MetadataSettings.cs, src/Snugshelf.Metadata/Notifications/**, src/Snugshelf.Metadata/People/**, src/Snugshelf.Metadata/Providers/**, src/Snugshelf.Metadata/Refresh/**, src/Snugshelf.Metadata/Similar/**, src/Snugshelf.Metadata/Themes/**, src/Snugshelf.Scanning/LibraryScanner.cs, src/Snugshelf.Server/Api/AdminContentEndpoints.cs, src/Snugshelf.Server/Api/*CLAUDE*.md, src/Snugshelf.Server/Api/CollectionEndpoints.cs, src/Snugshelf.Server/Api/DiscoverEndpoints.cs, src/Snugshelf.Server/Api/ItemEndpoints.cs, src/Snugshelf.Server/Api/PersonEndpoints.cs, src/Snugshelf.Server/Api/RecommendationEndpoints.cs, src/Snugshelf.Server/Api/RecommendationReader.cs, src/Snugshelf.Server/Api/RequestEndpoints.cs, src/Snugshelf.Server/Localization/TextKeys.Other.cs, src/Snugshelf.Server/SnugshelfHost.cs, src/Snugshelf.Server/Views/Engine/ViewFeatures.cs, src/Snugshelf.Server/Views/Enrichment/DiscoverEnrichers.cs, src/Snugshelf.Server/Views/Enrichment/EnrichmentRequest.cs, src/Snugshelf.Server/Views/Enrichment/ListEnrichers.cs, src/Snugshelf.Server/Views/Enrichment/ModelView.cs, src/Snugshelf.Server/Views/Kinds/Video/VideoSections.cs, src/Snugshelf.Server/Views/Routes/Browse/CollectionViewRoute.cs, src/Snugshelf.Server/Views/Routes/Browse/Discover*.cs, src/Snugshelf.Server/Views/Routes/Browse/DiscoverViewRoutes.cs, tests/Snugshelf.Addons.Abstractions.Tests/Views/ViewExamples.cs, tests/Snugshelf.ArchitectureTests/CatalogueLiterals*, tests/Snugshelf.Cleanup.Tests/**, tests/Snugshelf.Core.Tests/AddedAtRulesTests.cs, tests/Snugshelf.Core.Tests/Catalogue/**, tests/Snugshelf.Core.Tests/Integrations/ArrOwnershipResolverTests.cs, tests/Snugshelf.Import.Tests/Plex/PlexItemsTests.cs, tests/Snugshelf.Import.Tests/Plex/PlexMappingTests.cs, tests/Snugshelf.Import.Tests/Plex/PlexWatchlistTests.cs, tests/Snugshelf.Import.Tests/SourceSnapshotTests.cs, tests/Snugshelf.IntegrationTests/Addons/AddonSchemaTests.cs, tests/Snugshelf.IntegrationTests/Addons/AddonStoreLifecycleTests.cs, tests/Snugshelf.IntegrationTests/Addons/AddonStoreTests.cs, tests/Snugshelf.IntegrationTests/Addons/ThemeSourceTests.cs, tests/Snugshelf.IntegrationTests/Admin/**, tests/Snugshelf.IntegrationTests/Arr/ArrFakes.cs, tests/Snugshelf.IntegrationTests/Arr/ArrLibrarySyncTests.cs, tests/Snugshelf.IntegrationTests/Arr/ArrOwnershipTests.cs, tests/Snugshelf.IntegrationTests/Arr/ArrRequestSenderTests.cs, tests/Snugshelf.IntegrationTests/Arr/ArrTests.cs, tests/Snugshelf.IntegrationTests/Arr/RequestSyncTests.cs, tests/Snugshelf.IntegrationTests/Benchmarks/ArrBulkBenchmark.cs, tests/Snugshelf.IntegrationTests/Benchmarks/BenchmarkSupport.cs, tests/Snugshelf.IntegrationTests/Benchmarks/RematchBenchmark.cs, tests/Snugshelf.IntegrationTests/Benchmarks/ScanWritersBenchmark.cs, tests/Snugshelf.IntegrationTests/Cleanup/**, tests/Snugshelf.IntegrationTests/Collections/**, tests/Snugshelf.IntegrationTests/Etags/EtagScene.cs, tests/Snugshelf.IntegrationTests/Etags/ImageEtagCoverageTests.cs, tests/Snugshelf.IntegrationTests/Home/FeaturedCandidateCacheTests.cs, tests/Snugshelf.IntegrationTests/Home/LibraryBrowseTests.cs, tests/Snugshelf.IntegrationTests/Housekeeping/**, tests/Snugshelf.IntegrationTests/Import/Export/**, tests/Snugshelf.IntegrationTests/Import/Export/UserExportTests.cs, tests/Snugshelf.IntegrationTests/Import/ImportHarness.cs, tests/Snugshelf.IntegrationTests/Import/Plex/PlexSelfImportMappingTests.cs, tests/Snugshelf.IntegrationTests/Import/Plex/PlexSelfImportTests.cs, tests/Snugshelf.IntegrationTests/Import/Plex/PlexWatchlistRunTests.cs, tests/Snugshelf.IntegrationTests/Import/Rematch/ManualMatchTests.cs, tests/Snugshelf.IntegrationTests/Import/Rematch/RematchTests.cs, tests/Snugshelf.IntegrationTests/Import/Runs/**, tests/Snugshelf.IntegrationTests/Import/Runs/ImportMatchingAndSyncTests.cs, tests/Snugshelf.IntegrationTests/Import/Runs/ImportRunTests.cs, tests/Snugshelf.IntegrationTests/Import/Runs/RunHarness.cs, tests/Snugshelf.IntegrationTests/Import/StoredIdentityHashTests.cs, tests/Snugshelf.IntegrationTests/Items/**, tests/Snugshelf.IntegrationTests/Kinds/OrphanKindTests.cs, tests/Snugshelf.IntegrationTests/Kinds/RoleImportTests.cs, tests/Snugshelf.IntegrationTests/Libraries/LibraryTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/ClipRatingTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/Schedule/ExportTests.cs, tests/Snugshelf.IntegrationTests/LiveTv/Schedule/RatingTests.cs, tests/Snugshelf.IntegrationTests/Metadata/**, tests/Snugshelf.IntegrationTests/Migrations/CatalogueIds*, tests/Snugshelf.IntegrationTests/Notifications/**, tests/Snugshelf.IntegrationTests/OpenApi/**, tests/Snugshelf.IntegrationTests/Purge/PurgeTests.cs, tests/Snugshelf.IntegrationTests/Purge/SocialRowsTests.cs, tests/Snugshelf.IntegrationTests/Requests/**, tests/Snugshelf.IntegrationTests/Scanning/**, tests/Snugshelf.IntegrationTests/Similar/**, tests/Snugshelf.IntegrationTests/Social/**, tests/Snugshelf.IntegrationTests/Views/Engine/views-8.4-examples.json, tests/Snugshelf.IntegrationTests/Views/Enrichment/RawActionEnrichmentTests.cs, tests/Snugshelf.IntegrationTests/Views/Enrichment/RawRequestEnrichmentTests.cs, tests/Snugshelf.IntegrationTests/Views/Routes/Browse/DiscoverViewTests.cs, tests/Snugshelf.IntegrationTests/Views/Routes/Items/ItemViewRouteTests.cs, tests/Snugshelf.IntegrationTests/Views/Routes/Items/OwnListViewRouteTests.cs, tests/Snugshelf.Integrations.Tests/ArrLibraryRowsTests.cs, tests/Snugshelf.Integrations.Tests/RequestSyncRulesTests.cs, tests/Snugshelf.LibraryTypes.Video.Tests/ShowsHandlerTests.cs, tests/Snugshelf.Metadata.Tests/**, tests/Snugshelf.Server.Tests/OpenApi*, tests/Snugshelf.Server.Tests/Views/Enrichment/**, tests/Snugshelf.Server.Tests/Views/Enrichment/ModelActionTests.cs, tests/Snugshelf.Server.Tests/Views/Enrichment/ModelEnrichmentTests.cs, tests/Snugshelf.Server.Tests/Views/Enrichment/StorePolicyTests.cs, web/e2e/a11y.spec.ts, web/e2e/admin.spec.ts, web/e2e/discover-detail.spec.ts, web/e2e/integrations.spec.ts, web/src/api/schema.gen.ts, web/src/collections/**, web/src/collections/CollectionList.tsx, web/src/collections/CollectionPage.tsx, web/src/collections/collections.test.tsx, web/src/discover/**, web/src/i18n/locales/**, web/src/i18n/locales/de/collections.json, web/src/i18n/locales/de/libraries.json, web/src/i18n/locales/de/metadata.json, web/src/i18n/locales/en/collections.json, web/src/i18n/locales/en/libraries.json, web/src/i18n/locales/en/metadata.json, web/src/item/**, web/src/library/**, web/src/metadata/**, web/src/notifications/**, web/src/pages/**, web/src/people/**, web/src/requests/**, web/src/routes/**, web/src/routes/discover.tsx, web/src/social/**, web/src/ui/CLAUDE.md, tests/Snugshelf.IntegrationTests/Views/Routes/Browse/LibraryViewTests.cs]
shared: [docs/ROADMAP.md, CLAUDE.md, docs/README.md, src/Snugshelf.Core/CLAUDE.md, src/Snugshelf.Data/CLAUDE.md, src/Snugshelf.Metadata/CLAUDE.md, src/Snugshelf.Integrations/Requests/CLAUDE.md, src/Snugshelf.Server/CLAUDE.md, src/Snugshelf.Server/Views/CLAUDE.md, src/Snugshelf.Server/Views/Enrichment/CLAUDE.md, web/CLAUDE.md, web/src/requests/CLAUDE.md, web/src/item/CLAUDE.md, web/src/ui/CLAUDE.md, tests/CLAUDE.md, src/Snugshelf.Server/extensions.CLAUDE.md, web/e2e/CLAUDE.md]
depends_on: []
migrations: true
---

# M8 wave 2: catalogue ids

Work package: [2026-12-18-m8-catalogue-ids](../workpackages/2026-12-18-m8-catalogue-ids.md)

## Linked roadmap task

<!-- generated by plan-cli from the frontmatter, do not edit -->
- Catalogue ids: catalogue ids (provider plus key, further ids such as tvdb as a map) for requests, wishes, recommendations and notifications, the title kind (`movie`, `show`) kept next to them, with the API on `catalogueId` (`tmdb:12345`, breaking, WebUI and `openapi.json` follow); `Person`, `Collection` (kind `provider`), `AddedAtSource` (`provider` plus the provider, in the API too), series status and match key neutral (ADDONS.md 6.3); migrations for both providers with the data carried over

## Claimed files

<!-- generated by plan-cli from the frontmatter, do not edit -->
- `docs/ARCHITECTURE.md`
- `docs/OPEN_QUESTIONS.md`
- `docs/api/openapi.json`
- `docs/features/ADDONS.md`
- `docs/features/DATA_MODEL.md`
- `docs/features/REQUESTS.md`
- `docs/features/VIEWS.md`
- `docs/release/TESTPLAN.md`
- `src/Snugshelf.Cleanup/Rules/**`
- `src/Snugshelf.Core/Catalogue/**`
- `src/Snugshelf.Core/Entities/Import.cs`
- `src/Snugshelf.Core/Entities/Item.cs`
- `src/Snugshelf.Core/Entities/MediaRequest.cs`
- `src/Snugshelf.Core/Entities/Metadata.cs`
- `src/Snugshelf.Core/Entities/Notifications.cs`
- `src/Snugshelf.Core/Entities/Social.cs`
- `src/Snugshelf.Core/Entities/WatchlistWish.cs`
- `src/Snugshelf.Core/Events/DomainEvents.cs`
- `src/Snugshelf.Core/Import/ImportContracts.cs`
- `src/Snugshelf.Core/Integrations/ArrOwnershipResolver.cs`
- `src/Snugshelf.Core/Items/AddedAtRules.cs`
- `src/Snugshelf.Core/Notifications/NotificationContracts.cs`
- `src/Snugshelf.Core/Requests/**`
- `src/Snugshelf.Data.Postgres/Migrations/**`
- `src/Snugshelf.Data.Sqlite/Migrations/**`
- `src/Snugshelf.Data/Configurations/LibraryConfigurations.cs`
- `src/Snugshelf.Data/Configurations/MetadataConfigurations.cs`
- `src/Snugshelf.Data/Configurations/PlaylistConfigurations.cs`
- `src/Snugshelf.Data/Configurations/RequestConfigurations.cs`
- `src/Snugshelf.Data/Configurations/SocialConfigurations.cs`
- `src/Snugshelf.Data/Export/SocialExportParts.cs`
- `src/Snugshelf.Data/Housekeeping/**`
- `src/Snugshelf.Data/Libraries/LibraryRowsPurgeParticipant.cs`
- `src/Snugshelf.Data/Notifications/**`
- `src/Snugshelf.Data/Requests/**`
- `src/Snugshelf.Data/Social/**`
- `src/Snugshelf.Data/Users/SocialUserDeletionStep.cs`
- `src/Snugshelf.Import/Plex/PlexMapping.cs`
- `src/Snugshelf.Import/Plex/PlexTvApi.cs`
- `src/Snugshelf.Import/Runs/ImportRunJob.cs`
- `src/Snugshelf.Import/Watchlists/**`
- `src/Snugshelf.Integrations/Arr/ArrRequestSender.cs`
- `src/Snugshelf.Integrations/Requests/**`
- `src/Snugshelf.Integrations/Sync/RequestSync*.cs`
- `src/Snugshelf.Integrations/Sync/RequestSync.cs`
- `src/Snugshelf.LibraryTypes.Video/MoviePathParser.cs`
- `src/Snugshelf.LibraryTypes.Video/VideoNames.cs`
- `src/Snugshelf.Metadata/Anime/**`
- `src/Snugshelf.Metadata/Collections/**`
- `src/Snugshelf.Metadata/Discover/**`
- `src/Snugshelf.Metadata/Housekeeping/**`
- `src/Snugshelf.Metadata/Images/CandidatePosters.cs`
- `src/Snugshelf.Metadata/Items/**`
- `src/Snugshelf.Metadata/MetadataSettings.cs`
- `src/Snugshelf.Metadata/Notifications/**`
- `src/Snugshelf.Metadata/People/**`
- `src/Snugshelf.Metadata/Providers/**`
- `src/Snugshelf.Metadata/Refresh/**`
- `src/Snugshelf.Metadata/Similar/**`
- `src/Snugshelf.Metadata/Themes/**`
- `src/Snugshelf.Scanning/LibraryScanner.cs`
- `src/Snugshelf.Server/Api/AdminContentEndpoints.cs`
- `src/Snugshelf.Server/Api/*CLAUDE*.md`
- `src/Snugshelf.Server/Api/CollectionEndpoints.cs`
- `src/Snugshelf.Server/Api/DiscoverEndpoints.cs`
- `src/Snugshelf.Server/Api/ItemEndpoints.cs`
- `src/Snugshelf.Server/Api/PersonEndpoints.cs`
- `src/Snugshelf.Server/Api/RecommendationEndpoints.cs`
- `src/Snugshelf.Server/Api/RecommendationReader.cs`
- `src/Snugshelf.Server/Api/RequestEndpoints.cs`
- `src/Snugshelf.Server/Localization/TextKeys.Other.cs`
- `src/Snugshelf.Server/SnugshelfHost.cs`
- `src/Snugshelf.Server/Views/Engine/ViewFeatures.cs`
- `src/Snugshelf.Server/Views/Enrichment/DiscoverEnrichers.cs`
- `src/Snugshelf.Server/Views/Enrichment/EnrichmentRequest.cs`
- `src/Snugshelf.Server/Views/Enrichment/ListEnrichers.cs`
- `src/Snugshelf.Server/Views/Enrichment/ModelView.cs`
- `src/Snugshelf.Server/Views/Kinds/Video/VideoSections.cs`
- `src/Snugshelf.Server/Views/Routes/Browse/CollectionViewRoute.cs`
- `src/Snugshelf.Server/Views/Routes/Browse/Discover*.cs`
- `src/Snugshelf.Server/Views/Routes/Browse/DiscoverViewRoutes.cs`
- `tests/Snugshelf.Addons.Abstractions.Tests/Views/ViewExamples.cs`
- `tests/Snugshelf.ArchitectureTests/CatalogueLiterals*`
- `tests/Snugshelf.Cleanup.Tests/**`
- `tests/Snugshelf.Core.Tests/AddedAtRulesTests.cs`
- `tests/Snugshelf.Core.Tests/Catalogue/**`
- `tests/Snugshelf.Core.Tests/Integrations/ArrOwnershipResolverTests.cs`
- `tests/Snugshelf.Import.Tests/Plex/PlexItemsTests.cs`
- `tests/Snugshelf.Import.Tests/Plex/PlexMappingTests.cs`
- `tests/Snugshelf.Import.Tests/Plex/PlexWatchlistTests.cs`
- `tests/Snugshelf.Import.Tests/SourceSnapshotTests.cs`
- `tests/Snugshelf.IntegrationTests/Addons/AddonSchemaTests.cs`
- `tests/Snugshelf.IntegrationTests/Addons/AddonStoreLifecycleTests.cs`
- `tests/Snugshelf.IntegrationTests/Addons/AddonStoreTests.cs`
- `tests/Snugshelf.IntegrationTests/Addons/ThemeSourceTests.cs`
- `tests/Snugshelf.IntegrationTests/Admin/**`
- `tests/Snugshelf.IntegrationTests/Arr/ArrFakes.cs`
- `tests/Snugshelf.IntegrationTests/Arr/ArrLibrarySyncTests.cs`
- `tests/Snugshelf.IntegrationTests/Arr/ArrOwnershipTests.cs`
- `tests/Snugshelf.IntegrationTests/Arr/ArrRequestSenderTests.cs`
- `tests/Snugshelf.IntegrationTests/Arr/ArrTests.cs`
- `tests/Snugshelf.IntegrationTests/Arr/RequestSyncTests.cs`
- `tests/Snugshelf.IntegrationTests/Benchmarks/ArrBulkBenchmark.cs`
- `tests/Snugshelf.IntegrationTests/Benchmarks/BenchmarkSupport.cs`
- `tests/Snugshelf.IntegrationTests/Benchmarks/RematchBenchmark.cs`
- `tests/Snugshelf.IntegrationTests/Benchmarks/ScanWritersBenchmark.cs`
- `tests/Snugshelf.IntegrationTests/Cleanup/**`
- `tests/Snugshelf.IntegrationTests/Collections/**`
- `tests/Snugshelf.IntegrationTests/Etags/EtagScene.cs`
- `tests/Snugshelf.IntegrationTests/Etags/ImageEtagCoverageTests.cs`
- `tests/Snugshelf.IntegrationTests/Home/FeaturedCandidateCacheTests.cs`
- `tests/Snugshelf.IntegrationTests/Home/LibraryBrowseTests.cs`
- `tests/Snugshelf.IntegrationTests/Housekeeping/**`
- `tests/Snugshelf.IntegrationTests/Import/Export/**`
- `tests/Snugshelf.IntegrationTests/Import/Export/UserExportTests.cs`
- `tests/Snugshelf.IntegrationTests/Import/ImportHarness.cs`
- `tests/Snugshelf.IntegrationTests/Import/Plex/PlexSelfImportMappingTests.cs`
- `tests/Snugshelf.IntegrationTests/Import/Plex/PlexSelfImportTests.cs`
- `tests/Snugshelf.IntegrationTests/Import/Plex/PlexWatchlistRunTests.cs`
- `tests/Snugshelf.IntegrationTests/Import/Rematch/ManualMatchTests.cs`
- `tests/Snugshelf.IntegrationTests/Import/Rematch/RematchTests.cs`
- `tests/Snugshelf.IntegrationTests/Import/Runs/**`
- `tests/Snugshelf.IntegrationTests/Import/Runs/ImportMatchingAndSyncTests.cs`
- `tests/Snugshelf.IntegrationTests/Import/Runs/ImportRunTests.cs`
- `tests/Snugshelf.IntegrationTests/Import/Runs/RunHarness.cs`
- `tests/Snugshelf.IntegrationTests/Import/StoredIdentityHashTests.cs`
- `tests/Snugshelf.IntegrationTests/Items/**`
- `tests/Snugshelf.IntegrationTests/Kinds/OrphanKindTests.cs`
- `tests/Snugshelf.IntegrationTests/Kinds/RoleImportTests.cs`
- `tests/Snugshelf.IntegrationTests/Libraries/LibraryTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/ClipRatingTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/Schedule/ExportTests.cs`
- `tests/Snugshelf.IntegrationTests/LiveTv/Schedule/RatingTests.cs`
- `tests/Snugshelf.IntegrationTests/Metadata/**`
- `tests/Snugshelf.IntegrationTests/Migrations/CatalogueIds*`
- `tests/Snugshelf.IntegrationTests/Notifications/**`
- `tests/Snugshelf.IntegrationTests/OpenApi/**`
- `tests/Snugshelf.IntegrationTests/Purge/PurgeTests.cs`
- `tests/Snugshelf.IntegrationTests/Purge/SocialRowsTests.cs`
- `tests/Snugshelf.IntegrationTests/Requests/**`
- `tests/Snugshelf.IntegrationTests/Scanning/**`
- `tests/Snugshelf.IntegrationTests/Similar/**`
- `tests/Snugshelf.IntegrationTests/Social/**`
- `tests/Snugshelf.IntegrationTests/Views/Engine/views-8.4-examples.json`
- `tests/Snugshelf.IntegrationTests/Views/Enrichment/RawActionEnrichmentTests.cs`
- `tests/Snugshelf.IntegrationTests/Views/Enrichment/RawRequestEnrichmentTests.cs`
- `tests/Snugshelf.IntegrationTests/Views/Routes/Browse/DiscoverViewTests.cs`
- `tests/Snugshelf.IntegrationTests/Views/Routes/Items/ItemViewRouteTests.cs`
- `tests/Snugshelf.IntegrationTests/Views/Routes/Items/OwnListViewRouteTests.cs`
- `tests/Snugshelf.Integrations.Tests/ArrLibraryRowsTests.cs`
- `tests/Snugshelf.Integrations.Tests/RequestSyncRulesTests.cs`
- `tests/Snugshelf.LibraryTypes.Video.Tests/ShowsHandlerTests.cs`
- `tests/Snugshelf.Metadata.Tests/**`
- `tests/Snugshelf.Server.Tests/OpenApi*`
- `tests/Snugshelf.Server.Tests/Views/Enrichment/**`
- `tests/Snugshelf.Server.Tests/Views/Enrichment/ModelActionTests.cs`
- `tests/Snugshelf.Server.Tests/Views/Enrichment/ModelEnrichmentTests.cs`
- `tests/Snugshelf.Server.Tests/Views/Enrichment/StorePolicyTests.cs`
- `web/e2e/a11y.spec.ts`
- `web/e2e/admin.spec.ts`
- `web/e2e/discover-detail.spec.ts`
- `web/e2e/integrations.spec.ts`
- `web/src/api/schema.gen.ts`
- `web/src/collections/**`
- `web/src/collections/CollectionList.tsx`
- `web/src/collections/CollectionPage.tsx`
- `web/src/collections/collections.test.tsx`
- `web/src/discover/**`
- `web/src/i18n/locales/**`
- `web/src/i18n/locales/de/collections.json`
- `web/src/i18n/locales/de/libraries.json`
- `web/src/i18n/locales/de/metadata.json`
- `web/src/i18n/locales/en/collections.json`
- `web/src/i18n/locales/en/libraries.json`
- `web/src/i18n/locales/en/metadata.json`
- `web/src/item/**`
- `web/src/library/**`
- `web/src/metadata/**`
- `web/src/notifications/**`
- `web/src/pages/**`
- `web/src/people/**`
- `web/src/requests/**`
- `web/src/routes/**`
- `web/src/routes/discover.tsx`
- `web/src/social/**`
- `web/src/ui/CLAUDE.md`
- `tests/Snugshelf.IntegrationTests/Views/Routes/Browse/LibraryViewTests.cs`

Shared (bottleneck) files, change sparingly:
- `docs/ROADMAP.md`
- `CLAUDE.md`
- `docs/README.md`
- `src/Snugshelf.Core/CLAUDE.md`
- `src/Snugshelf.Data/CLAUDE.md`
- `src/Snugshelf.Metadata/CLAUDE.md`
- `src/Snugshelf.Integrations/Requests/CLAUDE.md`
- `src/Snugshelf.Server/CLAUDE.md`
- `src/Snugshelf.Server/Views/CLAUDE.md`
- `src/Snugshelf.Server/Views/Enrichment/CLAUDE.md`
- `web/CLAUDE.md`
- `web/src/requests/CLAUDE.md`
- `web/src/item/CLAUDE.md`
- `web/src/ui/CLAUDE.md`
- `tests/CLAUDE.md`
- `src/Snugshelf.Server/extensions.CLAUDE.md`
- `web/e2e/CLAUDE.md`

Changes migrations: only one claimed plan with migrations at a time.

## Tasks

Common rules for every agent: follow the global baseline and `src/CLAUDE.md`; stay inside the owned files; working
commits allowed, never touch `main`, never push; migrations only via `tools/add-migration.sh`; no Docker outside the
context `docker-host`; build and test parallelism at most floor(0.8 x cores / agents of the wave); end with
`VERIFY_LEVEL=quick node .claude/verify.js` green; stop every background shell before the final report. Wave 2
agents change no contract (DTO, route, interface signature, generated file) that T1 set; if one is needed, stop and
report it instead.

### T1: Value type, schema, migration and every shared contract (API break included)
- Goal: `CatalogueId` with its OpenAPI schema, the transitional provider constant, every entity, index and default change of scope 2, migration `CatalogueIds` with its test, and every contract rename of scopes 3 to 7 (DTOs, routes, router path, slot title, item `catalogueId`, collection `provider`, `addedAtProvider`, export keys, event, helper split) with src, tests and WebUI compiling; generated files regenerated.
- Owns: every claimed file (wave 1 runs alone); the docs of T5 excepted.
- Depends on: none
- Verify: `tools/check-migrations.sh`; `CatalogueIdTests`; `CatalogueIdsMigrationTests` on both providers; `openapi.json` matches acceptance criterion 5; quick verify green (incl. web lint, typecheck, unit tests, `api:check`).
- Brief:
  1. `src/Snugshelf.Core/Catalogue/CatalogueId.cs`: readonly record struct (provider id, key) with the rules of work package scope 1, `TryParse`, `Parse`, `ToString`, a type-level `JsonConverter` writing one string; `TransitionalCatalogue.TmdbProviderId = "tmdb"` with a two-line comment that the tmdb addon plan removes it. Tests `tests/Snugshelf.Core.Tests/Catalogue/CatalogueIdTests.cs` for acceptance criterion 1. In `src/Snugshelf.Server/SnugshelfHost.cs` add the schema transformer for `CatalogueId` after the `ItemKind` pattern (lines 293-316: reference id plus `type: string`, `pattern`, example `tmdb:603`) and a host test over the document.
  2. Entities `MediaRequest`, `WatchlistWish`, `Recommendation` (Social.cs), `UserNotification` (Notifications.cs), `Person`, `Collection`, `CollectionKind`, `Item`, `AddedAtSource` exactly as scope 2; `AlternateIds` as `Dictionary<string, string>?` stored like `MediaRequest.AiredEpisodes`; catalogue provider columns max 32, `AddedAtProvider` max 100 (an addon id), keys `ExternalId.MaxValueLength`. Indexes in `RequestConfigurations`, `PlaylistConfigurations`, `SocialConfigurations`, `MetadataConfigurations`, `LibraryConfigurations` with the same uniqueness and filters over the new columns (collection filter on kind `Provider`); `CollectionKind.Provider` replaces `Tmdb` at ordinal 0 (EF treats the CLR default as unset, so a `Manual` insert must never fall back to the DB default), `Collection.Kind` default `Provider` declared in the model and `Down` restoring the default `'Tmdb'` explicitly.
  3. `tools/add-migration.sh CatalogueIds`, then edit both migrations: order AddColumn -> copy SQL -> DropColumn explicitly in `Up` and `Down`, unique indexes created only after the copy (`RenameColumn` where only the name changes: `DiscoverSeenAt`, `MatchQuery`); `AlternateIds` written by SQL as `'{"tvdb":"' || "TvdbId" || '"}'` (stored tvdb ids are Sonarr integers; the migration test seeds one); NFO sets (kind `Tmdb`, `TmdbId` null) keep `ProviderId` and `ProviderKey` null; items with `Arr`/`Nfo` get `Provider`, `AddedAtProvider` `snugshelf.arr`/`snugshelf.nfo` and `UpdatedAt` = migration time. On SQLite every `Item` change (`AddedAtProvider` add/drop, `MatchQuery` rename) is native `ALTER TABLE ... ADD/DROP/RENAME COLUMN` via `migrationBuilder.Sql`, never an EF operation that rebuilds `Item` (it drops `Item_Search_*`). `Down` first runs a guard that fails the migration transaction before any change when a row carries a catalogue provider other than `tmdb` or an `AddedAtProvider` other than `snugshelf.arr`/`snugshelf.nfo`: Postgres a `DO $$ ... RAISE EXCEPTION ... $$` block, SQLite `CREATE TEMP TABLE` with `CHECK (n = 0)` filled by `INSERT ... SELECT COUNT(*)` over the offending rows; then it restores exactly (`UpdatedAt` excepted). Test `tests/Snugshelf.IntegrationTests/Migrations/CatalogueIdsMigrationTests.cs` after the pattern of `Kinds/NeutralItemKindsMigrationTests` with the seed and assertions of acceptance criterion 3 (`AlternateIds` compared as text).
  4. Contracts: split `DiscoverService.IsTmdbId` into a raw TMDB number check (kept for item external ids in `ItemExtras`, `SimilarItemsService`) and a catalogue title check (kind plus `CatalogueId`: malformed or a `tmdb` key that is not a positive number -> 400 `discover.id_invalid`; any other provider -> not found, so `other:603` answers 404); `IDiscoverTitles` and every title API take `CatalogueId`. Rename `TmdbId` to `CatalogueId` in the ten schemas (input DTOs `WishRequest`, `RequestCreate`, `RecommendationInput` keep a `string` field `catalogueId` parsed by the service into 400 `discover.id_invalid`; output DTOs use the `CatalogueId` type), the three route templates and the query parameter `catalogueId`, the sort value `catalogueId`; add `catalogueId` to the item view (built from the item's external id of `TransitionalCatalogue.TmdbProviderId`), `provider` to collection views, `addedAtProvider` to item views; `RequestBecameAvailable.CatalogueId`; export keys of scope 6; view routes `discover/{kind}/{catalogueId}` and `.../request` parse `CatalogueId`; `VideoSections` "can be recommended" reads the item's catalogue id. Replace the `"tmdb"` literals in `Snugshelf.Core` and `Snugshelf.Data` by the constant (incl. `ArrOwnershipResolver`, `RecommendationService`) and use it in every catalogue-to-item join (`RequestViews.cs:104`, `DiscoverService.cs:172/468`, `LocalTitles.cs:80`, `EpisodeNotifiers.cs:38`, `RecommendationService`); add `TransitionalAddedAtProviders.Arr`/`Nfo` next to `AddedAtRules`. `ArrLibraryEntry` and `JobLockKeys.ArrRequest` keep their shape; callers pass the request's key when its provider is `tmdb`. Every `AddedAt` writer sets source and provider together; the import concurrency guard (`ImportRunJob.cs:491`) compares `AddedAtProvider` as well. Rename the JSON fixture rows of `Server.Tests/Views/Enrichment/ModelActionTests.cs` and `ModelEnrichmentTests.cs` and the `CollectionEnricher` in `ListEnrichers.cs` here; wave 2 does not touch these three files. Update OpenAPI descriptions that name the old fields (`PersonEndpoints`, `CollectionEndpoints`).
  5. Regenerate `openapi.json` (Debug build) and `schema.gen.ts` (`npm run api:generate`); WebUI: router path `/discover/$kind/$catalogueId`, links in notifications and recommendations, slot title `{ kind, catalogueId, itemId, name }` from `item.catalogueId`, collections by kind `provider`, admin content column and its text key in every locale, every compile and test fixture; no new UI element.
  6. Add the architecture test of acceptance criterion 2 (source scan for `"tmdb"` in `Snugshelf.Core` and `Snugshelf.Data` with a negative control). Fix every test that breaks with the mechanical rename; behaviour tests of acceptance criteria 4 and 6 to 14 belong to wave 2. Report every changed file outside the claims.

### T2: Discover, wishes, requests and view routes (behaviour and tests)
- Goal: the discover and request behaviour of acceptance criteria 6 and 7, wish uniqueness, the view routes and the 8.4 examples.
- Owns: `src/Snugshelf.Metadata/Discover/**` except `DiscoverPeople.cs`; `src/Snugshelf.Integrations/Requests/**`; `src/Snugshelf.Integrations/Sync/RequestSync*.cs`; `src/Snugshelf.Integrations/Arr/ArrRequestSender.cs`; `src/Snugshelf.Data/Requests/**`; `src/Snugshelf.Server/Api/DiscoverEndpoints.cs`, `RequestEndpoints.cs`; `src/Snugshelf.Server/Views/Routes/Browse/Discover*.cs`; `src/Snugshelf.Server/Views/Enrichment/DiscoverEnrichers.cs`; `src/Snugshelf.Import/Watchlists/**`; `docs/features/VIEWS.md`; `tests/Snugshelf.IntegrationTests/Views/Engine/views-8.4-examples.json`; `tests/Snugshelf.Addons.Abstractions.Tests/Views/ViewExamples.cs`; `web/src/discover/**`, `web/src/requests/**`, `web/src/routes/discover.tsx`, `web/e2e/discover-detail.spec.ts`, `web/e2e/a11y.spec.ts`, `web/e2e/integrations.spec.ts`; tests `IntegrationTests/Requests/**`, `IntegrationTests/Metadata/Discover*`, `IntegrationTests/Arr/ArrRequestSenderTests.cs`, `IntegrationTests/Arr/RequestSyncTests.cs`, `IntegrationTests/Views/Routes/Browse/DiscoverViewTests.cs`, `IntegrationTests/Views/Enrichment/RawRequestEnrichmentTests.cs`, `IntegrationTests/Import/Plex/PlexWatchlist*`, `IntegrationTests/Home/LibraryBrowseTests.cs`, `Metadata.Tests/Discover*`, `Server.Tests/Views/Enrichment/StorePolicyTests.cs`.
- Depends on: T1
- Verify: quick verify green; the tests of acceptance criteria 6 and 7, the wish rows of criterion 4 and the requests part of criterion 14 (`RequestExportTests`); `ViewSchemaTests` green.
- Brief: Add host tests with the exact values of acceptance criteria 6 and 7 and the wish uniqueness cases of criterion 4 (both providers). VIEWS.md lines 196, 599, 600 and the 8.4 example `RequestView` become `catalogueId` / `discover/movie/tmdb:693134`, changed in VIEWS.md and both copies in the same commit (8.4 copy rule, `tests/CLAUDE.md`). The WebUI route test loads `/discover/movie/tmdb:603` and `/discover/movie/tmdb%3A603`; the E2E files use the new form. Fix behaviour gaps the tests uncover inside the owned files only.

### T3: Recommendations, notifications and export (behaviour and tests)
- Goal: acceptance criteria 8, 13 and 14 and recommendation uniqueness.
- Owns: `src/Snugshelf.Data/Social/**`, `src/Snugshelf.Data/Notifications/**`, `src/Snugshelf.Data/Export/SocialExportParts.cs`, `src/Snugshelf.Metadata/Notifications/**`, `src/Snugshelf.Server/Api/RecommendationEndpoints.cs`, `RecommendationReader.cs`, `web/src/social/**`, `web/src/notifications/**`; tests `IntegrationTests/Social/**`, `IntegrationTests/Notifications/**`, `IntegrationTests/Purge/SocialRowsTests.cs`, `IntegrationTests/Import/Export/**`.
- Depends on: T1
- Verify: quick verify green; the tests of acceptance criteria 8 and 13, the social part of criterion 14 and the recommendation rows of criterion 4.
- Brief: Host tests with exact values: recommendation create and recipients by catalogue id, invalid id 400 with today's code; aired notification seeded with today's dedupe key `aired:{key}:{s}x{e}` is not created again; social export values. `RequestExportTests.cs` belongs to T2 (requests part).

### T4: People, collections, added-at source, items and admin content (behaviour and tests)
- Goal: acceptance criteria 9 to 12 and the person and collection uniqueness rows of criterion 4.
- Owns: `src/Snugshelf.Metadata/Refresh/**`, `People/**`, `Collections/**`, `Discover/DiscoverPeople.cs`, `Items/**`, `Housekeeping/**`, `Similar/**`; `src/Snugshelf.Core/Items/AddedAtRules.cs`; `src/Snugshelf.Scanning/LibraryScanner.cs`; `src/Snugshelf.Import/Runs/ImportRunJob.cs`; `src/Snugshelf.Cleanup/Rules/**`; `src/Snugshelf.Data/Housekeeping/**`; `src/Snugshelf.Server/Api/AdminContentEndpoints.cs`; `src/Snugshelf.Server/Views/Routes/Browse/CollectionViewRoute.cs`; `web/src/metadata/**`, `web/src/collections/**`, `web/src/item/**`, `web/src/people/**`, `web/src/pages/**`, `web/src/library/**`, `web/e2e/admin.spec.ts`; tests `IntegrationTests/Metadata/**` except `Discover*`, `IntegrationTests/Collections/**`, `Admin/**`, `Scanning/**`, `Housekeeping/**`, `Cleanup/**`, `Similar/**`, `Items/**`, `IntegrationTests/Import/Runs/**`, `Core.Tests/AddedAtRulesTests.cs`, `Metadata.Tests/**` except `Discover*`, `Cleanup.Tests/**`.
- Depends on: T1
- Verify: quick verify green; the tests of acceptance criteria 9 to 12 and the person and collection rows of criterion 4.
- Brief: Host tests with exact values: item `catalogueId` with and without tmdb external id; TMDB collection `provider: "tmdb"`, NFO set `provider: null`, `POST /collections` kind `provider` refused; added-at of an *arr-dated scan and the import overwrite leaving (`import`, `null`); refresh reuses person and TMDB collection by provider key and finds the NFO set by `NameKey` (the person lookup orders by `ProviderKey != null` as it did by `TmdbId != null`); retention by `CatalogueSeenAt`; admin content sort `tmdb:99` before `tmdb:603` (provider, key length, key).

### T5: Docs, full run and finish
- Goal: decision, domain docs, release test plan, CLAUDE.md upkeep, the full IntegrationTests run and the roadmap tick.
- Owns: `docs/OPEN_QUESTIONS.md`, `docs/ARCHITECTURE.md`, `docs/features/DATA_MODEL.md`, `docs/features/ADDONS.md`, `docs/features/REQUESTS.md`, `docs/release/TESTPLAN.md`, the shared CLAUDE.md files, `docs/README.md`, `docs/ROADMAP.md`, the new sub-files of `src/Snugshelf.Server/Api/` and `Api/etags.CLAUDE.md` (its `{tmdbId}` routes).
- Depends on: T2, T3, T4
- Verify: `wc -c src/Snugshelf.Server/Api/CLAUDE.md` below 15000; full `Snugshelf.IntegrationTests` by `dotnet test` green on a CI-style `postgres:18` on `docker-host` (`SNUGSHELF_TEST_PG`) and on SQLite; quick verify green on the final tree.
- Brief: Runs in the main session. Record D166 (the seven decisions of the work package goal, the `Down` refusal, the invariant catalogue provider id = `ExternalId.Provider`). DATA_MODEL rows of the seven entities; ADDONS.md 2.2 and 6.3 rows of catalogue ids, `Person`, `Collection`, `AddedAtSource`, series status, match key and `UserNotification` marked built; REQUESTS and ARCHITECTURE (191, 194) for `catalogueId`; the CLAUDE.md files of the inventory (`web/CLAUDE.md`, `web/src/routes/CLAUDE.md`, `src/Snugshelf.Server/Views/Enrichment/CLAUDE.md`, the Server sub-file table). TESTPLAN section 31: items per acceptance criterion and the mixed states image x database (old image refuses the newer schema, D50; new image backs up, then migrates; `Down` only by restore) and old client x new API (reads and writes of an open old WebUI tab answer 400 until reload; bookmarks `/discover/{kind}/{number}` stay 400, no redirect; API-key clients and view clients holding `discover/movie/603` get 400 or `view.not_found`; export consumers see `catalogueId`; delta sync clients get the changed items through `UpdatedAt`), each with evidence or "not checkable". Split `src/Snugshelf.Server/Api/CLAUDE.md` per `rules/claude-md.md`. Run the full IntegrationTests as stated, tick the acceptance criteria and the roadmap task.

## Waves

- Wave 1: T1 (alone; the schema and contract change breaks every consumer)
- Wave 2: T2, T3, T4 (parallel; disjoint owned files; contracts fixed by T1; each in its own worktree forked from the plan branch, merged one after another with quick verify after each)
- Wave 3: T5 (main session)

## Tests to add

- `Core.Tests/Catalogue/CatalogueIdTests` and the OpenAPI schema host test (T1).
- `IntegrationTests/Migrations/CatalogueIdsMigrationTests`, both providers, incl. NFO collection, `UpdatedAt`, SQLite triggers, `Down` refusal (T1).
- Architecture source scan for `"tmdb"` in Core and Data with a negative control (T1).
- Uniqueness host tests per entity of acceptance criterion 4 (T2 wishes, T3 recommendations, T4 people and collections).
- Discover, request, view route and body validation cases of criterion 6; tvdb send of criterion 7; route test of both URL forms (T2).
- Recommendation, aired dedupe and export cases (T3).
- Item `catalogueId`, collection provider, added-at provider incl. import overwrite, refresh linking, admin sort (T4).

## Doc artifacts to update

- `docs/OPEN_QUESTIONS.md` D166; `docs/features/DATA_MODEL.md`; `docs/features/ADDONS.md` 2.2 and 6.3; `docs/features/REQUESTS.md`; `docs/features/VIEWS.md` (T2); `docs/ARCHITECTURE.md`; `docs/release/TESTPLAN.md` section 31.
- `docs/api/openapi.json` via the Debug build, `web/src/api/schema.gen.ts` via `npm run api:generate` (T1).
- CLAUDE.md of `Snugshelf.Core`, `Snugshelf.Data`, `Snugshelf.Metadata`, `Snugshelf.Integrations/Requests`, `Snugshelf.Server` (sub-file table), `Snugshelf.Server/Api` (split), `Snugshelf.Server/Views`, `Snugshelf.Server/Views/Enrichment`, `web`, `web/src/routes` and the web areas `requests`, `item`, `ui`; `docs/README.md` when a sub-file is added.
- `docs/ROADMAP.md`: tick "Catalogue ids".

## Verification steps

1. After each wave and each wave 2 merge: `plan-cli merge-check 2026-12-18-m8-catalogue-ids` and `VERIFY_LEVEL=quick node .claude/verify.js` in the plan worktree.
2. T5: full `Snugshelf.IntegrationTests` by `dotnet test` on a CI-style `postgres:18` on `docker-host` (`SNUGSHELF_TEST_PG`; the Testcontainers fixture runs out of `/dev/shm` on a full run) and on SQLite.
3. Final tree: green quick verify stamp, audit GREEN, then `plan-cli merge`. Qualified CI: no local full run through `verify.js`; after the developer's push ci-watch follows the origin/main pipeline, then the post-merge checks.
