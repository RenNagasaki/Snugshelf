using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class NeutralCoreTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ExternalService",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AddonId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    BaseUrl = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    SecretEncrypted = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    Settings = table.Column<string>(type: "TEXT", maxLength: 16000, nullable: false),
                    WebhookSecretHash = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalService", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FeedEntryState",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    SourceKind = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ExternalId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    WatchedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    PositionSeconds = table.Column<int>(type: "INTEGER", nullable: true),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FeedEntryState", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FeedEntryState_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FeedSource",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AddonId = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    ExternalId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    ThumbnailUrl = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    FetchState = table.Column<string>(type: "TEXT", maxLength: 8000, nullable: true),
                    LastFetchedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    FailedRuns = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FeedSource", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ExternalHolding",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ServiceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ExternalEntryKey = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    ContentKind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    QualityKey = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    HeldSeasons = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    SyncedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalHolding", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExternalHolding_ExternalService_ServiceId",
                        column: x => x.ServiceId,
                        principalTable: "ExternalService",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ExternalPendingAction",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ServiceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ActionKind = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    Payload = table.Column<string>(type: "TEXT", maxLength: 20000, nullable: false),
                    LibraryId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CandidateId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Attempts = table.Column<int>(type: "INTEGER", nullable: false),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalPendingAction", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExternalPendingAction_CleanupCandidate_CandidateId",
                        column: x => x.CandidateId,
                        principalTable: "CleanupCandidate",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ExternalPendingAction_ExternalService_ServiceId",
                        column: x => x.ServiceId,
                        principalTable: "ExternalService",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ExternalPendingAction_Library_LibraryId",
                        column: x => x.LibraryId,
                        principalTable: "Library",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "ExternalServiceTarget",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ServiceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ContentKind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Quality = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    IsDefault = table.Column<bool>(type: "INTEGER", nullable: false),
                    Settings = table.Column<string>(type: "TEXT", maxLength: 16000, nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalServiceTarget", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ExternalServiceTarget_ExternalService_ServiceId",
                        column: x => x.ServiceId,
                        principalTable: "ExternalService",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FeedEntry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    FeedSourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ExternalId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Title = table.Column<string>(type: "TEXT", maxLength: 500, nullable: false),
                    PublishedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ThumbnailUrl = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    FetchedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    UnavailableAt = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FeedEntry", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FeedEntry_FeedSource_FeedSourceId",
                        column: x => x.FeedSourceId,
                        principalTable: "FeedSource",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FeedFollow",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    LibraryId = table.Column<Guid>(type: "TEXT", nullable: false),
                    FeedSourceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FeedFollow", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FeedFollow_FeedSource_FeedSourceId",
                        column: x => x.FeedSourceId,
                        principalTable: "FeedSource",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_FeedFollow_Library_LibraryId",
                        column: x => x.LibraryId,
                        principalTable: "Library",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_FeedFollow_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ExternalHoldingCatalogueId",
                columns: table => new
                {
                    HoldingId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Provider = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Key = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalHoldingCatalogueId", x => new { x.HoldingId, x.Provider });
                    table.ForeignKey(
                        name: "FK_ExternalHoldingCatalogueId_ExternalHolding_HoldingId",
                        column: x => x.HoldingId,
                        principalTable: "ExternalHolding",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Ids are kept, so the webhook URL /hooks/arr/{id} configured in Sonarr and Radarr keeps working. json_patch onto
            // '{}' drops the null members, as the settings serializer omits nulls.
            migrationBuilder.Sql("""
                INSERT INTO "ExternalService" ("Id", "AddonId", "Kind", "Name", "BaseUrl", "SecretEncrypted", "Settings", "WebhookSecretHash", "CreatedAt", "Version")
                SELECT "Id", 'snugshelf.arr', lower("Kind"), "Name", "BaseUrl", "ApiKeyEncrypted",
                    json('{"pathMappings":' || "PathMappings" || ',"removeEntryAfterDelete":' || CASE WHEN "RemoveEntryAfterDelete" THEN 'true' ELSE 'false' END || '}'),
                    "WebhookSecretHash", "CreatedAt", "Version"
                FROM "ArrInstance";

                INSERT INTO "ExternalServiceTarget" ("Id", "ServiceId", "ContentKind", "Name", "Quality", "IsDefault", "Settings", "CreatedAt", "Version")
                SELECT "Id", "ArrInstanceId", CASE "Kind" WHEN 'Radarr' THEN 'movie' ELSE 'series' END, "Name",
                    CASE WHEN "Is4K" THEN 'uhd' ELSE 'standard' END, "IsDefault",
                    json_patch('{}', '{"qualityProfileId":' || "QualityProfileId"
                        || ',"rootFolderPath":' || json_quote("RootFolderPath")
                        || ',"tags":' || "Tags"
                        || ',"minimumAvailability":' || CASE "MinimumAvailability" WHEN 'Announced' THEN '"announced"' WHEN 'InCinemas' THEN '"inCinemas"' WHEN 'Released' THEN '"released"' ELSE 'null' END
                        || ',"seriesType":' || CASE "SeriesType" WHEN 'Standard' THEN '"standard"' WHEN 'Daily' THEN '"daily"' WHEN 'Anime' THEN '"anime"' ELSE 'null' END
                        || ',"seasonFolders":' || CASE WHEN "SeasonFolders" IS NULL THEN 'null' WHEN "SeasonFolders" THEN 'true' ELSE 'false' END
                        || ',"animeQualityProfileId":' || COALESCE(CAST("AnimeQualityProfileId" AS TEXT), 'null')
                        || ',"animeRootFolderPath":' || json_quote("AnimeRootFolderPath")
                        || ',"animeTags":' || "AnimeTags"
                        || ',"searchOnAdd":' || CASE WHEN "SearchOnAdd" THEN 'true' ELSE 'false' END
                        || ',"tagRequestsWithUser":' || CASE WHEN "TagRequestsWithUser" THEN 'true' ELSE 'false' END
                        || '}'),
                    "CreatedAt", "Version"
                FROM "ArrRequestTarget";

                INSERT INTO "ExternalHolding" ("Id", "ServiceId", "ExternalEntryKey", "ContentKind", "QualityKey", "HeldSeasons", "SyncedAt")
                SELECT "Id", "ArrInstanceId", CAST("EntryId" AS TEXT), CASE "Kind" WHEN 'Movie' THEN 'movie' ELSE 'series' END,
                    CAST("QualityProfileId" AS TEXT), "HeldSeasons", "SyncedAt"
                FROM "ArrLibraryEntry";

                INSERT INTO "ExternalHoldingCatalogueId" ("HoldingId", "Provider", "Key")
                SELECT "Id", 'tmdb', "TmdbId" FROM "ArrLibraryEntry" WHERE "TmdbId" IS NOT NULL
                UNION ALL
                SELECT "Id", 'tvdb', "TvdbId" FROM "ArrLibraryEntry" WHERE "TvdbId" IS NOT NULL;

                INSERT INTO "ExternalPendingAction" ("Id", "ServiceId", "ActionKind", "Payload", "LibraryId", "CandidateId", "CreatedAt", "Attempts", "LastError")
                SELECT "Id", "ArrInstanceId", 'unmonitor-' || lower("Kind"), "ArrIds", "LibraryId", "CandidateId", "CreatedAt", "Attempts", "LastError"
                FROM "ArrUnmonitorPending";

                INSERT INTO "FeedEntryState" ("Id", "UserId", "SourceKind", "ExternalId", "WatchedAt", "PositionSeconds", "UpdatedAt")
                SELECT "Id", "UserId", 'snugshelf.youtube', "VideoId", "WatchedAt", "PositionSeconds", "UpdatedAt"
                FROM "YouTubeVideoState";
                """);

            // MediaRequest is rebuilt by hand before the old tables go: dropping ArrRequestTarget or ArrInstance would fire
            // ON DELETE SET NULL on it (PRAGMA foreign_keys is a no-op inside the migration transaction).
            migrationBuilder.Sql("""
                CREATE TABLE "ef_temp_MediaRequest" (
                    "Id" TEXT NOT NULL CONSTRAINT "PK_MediaRequest" PRIMARY KEY,
                    "AiredEpisodes" TEXT NULL,
                    "AiredEpisodesAt" INTEGER NULL,
                    "AlternateIds" TEXT NULL,
                    "AvailableAt" INTEGER NULL,
                    "CatalogueKey" TEXT NOT NULL,
                    "CatalogueProvider" TEXT NOT NULL,
                    "CreatedAt" INTEGER NOT NULL,
                    "DecidedAt" INTEGER NULL,
                    "DecidedByUserId" TEXT NULL,
                    "DeclineReason" TEXT NULL,
                    "ExternalEntryKey" TEXT NULL,
                    "FailureCode" TEXT NULL,
                    "Is4K" INTEGER NOT NULL,
                    "Kind" TEXT NOT NULL,
                    "LastCheckedAt" INTEGER NULL,
                    "PosterPath" TEXT NULL,
                    "Seasons" TEXT NULL,
                    "SentAt" INTEGER NULL,
                    "ServiceId" TEXT NULL,
                    "Status" TEXT NOT NULL,
                    "TargetId" TEXT NULL,
                    "TargetSettings" TEXT NULL,
                    "Title" TEXT NOT NULL,
                    "UserId" TEXT NOT NULL,
                    "Version" INTEGER NOT NULL,
                    "Year" INTEGER NULL,
                    CONSTRAINT "FK_MediaRequest_ExternalServiceTarget_TargetId" FOREIGN KEY ("TargetId") REFERENCES "ExternalServiceTarget" ("Id") ON DELETE SET NULL,
                    CONSTRAINT "FK_MediaRequest_ExternalService_ServiceId" FOREIGN KEY ("ServiceId") REFERENCES "ExternalService" ("Id") ON DELETE SET NULL,
                    CONSTRAINT "FK_MediaRequest_User_DecidedByUserId" FOREIGN KEY ("DecidedByUserId") REFERENCES "User" ("Id") ON DELETE SET NULL,
                    CONSTRAINT "FK_MediaRequest_User_UserId" FOREIGN KEY ("UserId") REFERENCES "User" ("Id") ON DELETE CASCADE
                );

                INSERT INTO "ef_temp_MediaRequest" ("Id", "AiredEpisodes", "AiredEpisodesAt", "AlternateIds", "AvailableAt", "CatalogueKey", "CatalogueProvider",
                    "CreatedAt", "DecidedAt", "DecidedByUserId", "DeclineReason", "ExternalEntryKey", "FailureCode", "Is4K", "Kind", "LastCheckedAt", "PosterPath",
                    "Seasons", "SentAt", "ServiceId", "Status", "TargetId", "TargetSettings", "Title", "UserId", "Version", "Year")
                SELECT "Id", "AiredEpisodes", "AiredEpisodesAt", "AlternateIds", "AvailableAt", "CatalogueKey", "CatalogueProvider",
                    "CreatedAt", "DecidedAt", "DecidedByUserId", "DeclineReason", CAST("ArrEntryId" AS TEXT), "FailureCode", "Is4K", "Kind", "LastCheckedAt", "PosterPath",
                    "Seasons", "SentAt", "ArrInstanceId", "Status", "TargetId",
                    CASE WHEN "QualityProfileId" IS NULL AND "RootFolderPath" IS NULL AND "Tags" IS NULL THEN NULL
                        ELSE json_patch('{}', '{"qualityProfileId":' || COALESCE(CAST("QualityProfileId" AS TEXT), 'null')
                            || ',"rootFolderPath":' || json_quote("RootFolderPath") || ',"tags":' || COALESCE("Tags", 'null') || '}') END,
                    "Title", "UserId", "Version", "Year"
                FROM "MediaRequest";

                DROP TABLE "MediaRequest";

                ALTER TABLE "ef_temp_MediaRequest" RENAME TO "MediaRequest";

                CREATE INDEX "IX_MediaRequest_DecidedByUserId" ON "MediaRequest" ("DecidedByUserId");

                CREATE INDEX "IX_MediaRequest_Kind_CatalogueProvider_CatalogueKey" ON "MediaRequest" ("Kind", "CatalogueProvider", "CatalogueKey");

                CREATE INDEX "IX_MediaRequest_ServiceId" ON "MediaRequest" ("ServiceId");

                CREATE INDEX "IX_MediaRequest_Status" ON "MediaRequest" ("Status");

                CREATE INDEX "IX_MediaRequest_TargetId" ON "MediaRequest" ("TargetId");

                CREATE INDEX "IX_MediaRequest_UserId_CreatedAt" ON "MediaRequest" ("UserId", "CreatedAt");
                """);

            migrationBuilder.DropTable(
                name: "ArrLibraryEntry");

            migrationBuilder.DropTable(
                name: "ArrRequestTarget");

            migrationBuilder.DropTable(
                name: "ArrUnmonitorPending");

            migrationBuilder.DropTable(
                name: "YouTubeVideoState");

            migrationBuilder.DropTable(
                name: "ArrInstance");

            migrationBuilder.CreateIndex(
                name: "IX_ExternalHolding_ServiceId_ExternalEntryKey",
                table: "ExternalHolding",
                columns: new[] { "ServiceId", "ExternalEntryKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExternalHoldingCatalogueId_Provider_Key",
                table: "ExternalHoldingCatalogueId",
                columns: new[] { "Provider", "Key" });

            migrationBuilder.CreateIndex(
                name: "IX_ExternalPendingAction_CandidateId",
                table: "ExternalPendingAction",
                column: "CandidateId");

            migrationBuilder.CreateIndex(
                name: "IX_ExternalPendingAction_LibraryId",
                table: "ExternalPendingAction",
                column: "LibraryId");

            migrationBuilder.CreateIndex(
                name: "IX_ExternalPendingAction_ServiceId",
                table: "ExternalPendingAction",
                column: "ServiceId");

            migrationBuilder.CreateIndex(
                name: "IX_ExternalServiceTarget_DefaultPerKind",
                table: "ExternalServiceTarget",
                columns: new[] { "ContentKind", "Quality" },
                unique: true,
                filter: "\"IsDefault\"");

            migrationBuilder.CreateIndex(
                name: "IX_ExternalServiceTarget_ServiceId_Name",
                table: "ExternalServiceTarget",
                columns: new[] { "ServiceId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FeedEntry_FeedSourceId_ExternalId",
                table: "FeedEntry",
                columns: new[] { "FeedSourceId", "ExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FeedEntry_FeedSourceId_PublishedAt",
                table: "FeedEntry",
                columns: new[] { "FeedSourceId", "PublishedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_FeedEntryState_UpdatedAt",
                table: "FeedEntryState",
                column: "UpdatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_FeedEntryState_UserId_SourceKind_ExternalId",
                table: "FeedEntryState",
                columns: new[] { "UserId", "SourceKind", "ExternalId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FeedFollow_FeedSourceId",
                table: "FeedFollow",
                column: "FeedSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_FeedFollow_LibraryId",
                table: "FeedFollow",
                column: "LibraryId");

            migrationBuilder.CreateIndex(
                name: "IX_FeedFollow_UserId_LibraryId_FeedSourceId",
                table: "FeedFollow",
                columns: new[] { "UserId", "LibraryId", "FeedSourceId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FeedSource_AddonId_ExternalId",
                table: "FeedSource",
                columns: new[] { "AddonId", "ExternalId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Refuses before any change when a row cannot be represented in the old *arr and YouTube tables (another addon,
            // kind, quality or source kind, settings the old columns cannot hold, a non-numeric *arr key, any feed row).
            migrationBuilder.Sql("""
                CREATE TEMP TABLE "NeutralCoreTablesDownGuard" ("Rows" INTEGER NOT NULL, CONSTRAINT "NeutralCoreTablesDownGuard" CHECK ("Rows" = 0));
                INSERT INTO "NeutralCoreTablesDownGuard" ("Rows")
                SELECT (SELECT COUNT(*) FROM "ExternalService"
                        WHERE "AddonId" <> 'snugshelf.arr' OR "Kind" NOT IN ('sonarr', 'radarr')
                          OR length(json_extract("Settings", '$.pathMappings')) > 8000)
                    + (SELECT COUNT(*) FROM "ExternalService" AS s, json_each(s."Settings") AS k
                        WHERE k."key" NOT IN ('pathMappings', 'removeEntryAfterDelete'))
                    + (SELECT COUNT(*) FROM "ExternalServiceTarget"
                        WHERE "ContentKind" NOT IN ('movie', 'series') OR "Quality" NOT IN ('standard', 'uhd')
                          OR json_type("Settings", '$.qualityProfileId') IS NOT 'integer'
                          OR json_type("Settings", '$.rootFolderPath') IS NOT 'text'
                          OR length(json_extract("Settings", '$.rootFolderPath')) > 2048
                          OR length(json_extract("Settings", '$.animeRootFolderPath')) > 2048
                          OR length(json_extract("Settings", '$.tags')) > 4000
                          OR length(json_extract("Settings", '$.animeTags')) > 4000
                          OR json_extract("Settings", '$.minimumAvailability') NOT IN ('announced', 'inCinemas', 'released')
                          OR json_extract("Settings", '$.seriesType') NOT IN ('standard', 'daily', 'anime'))
                    + (SELECT COUNT(*) FROM "ExternalServiceTarget" AS t, json_each(t."Settings") AS k
                        WHERE k."key" NOT IN ('qualityProfileId', 'rootFolderPath', 'tags', 'minimumAvailability', 'seriesType', 'seasonFolders',
                          'animeQualityProfileId', 'animeRootFolderPath', 'animeTags', 'searchOnAdd', 'tagRequestsWithUser'))
                    + (SELECT COUNT(*) FROM "MediaRequest"
                        WHERE length(json_extract("TargetSettings", '$.rootFolderPath')) > 2048
                          OR length(json_extract("TargetSettings", '$.tags')) > 4000
                          OR ("ExternalEntryKey" IS NOT NULL AND NOT ("ExternalEntryKey" <> '' AND "ExternalEntryKey" NOT GLOB '*[^0-9]*'
                            AND length("ExternalEntryKey") <= 10 AND CAST("ExternalEntryKey" AS INTEGER) <= 2147483647)))
                    + (SELECT COUNT(*) FROM "MediaRequest" AS r, json_each(r."TargetSettings") AS k
                        WHERE k."key" NOT IN ('qualityProfileId', 'rootFolderPath', 'tags'))
                    + (SELECT COUNT(*) FROM "ExternalHolding"
                        WHERE "ContentKind" NOT IN ('movie', 'series')
                          OR NOT ("ExternalEntryKey" <> '' AND "ExternalEntryKey" NOT GLOB '*[^0-9]*' AND length("ExternalEntryKey") <= 10
                            AND CAST("ExternalEntryKey" AS INTEGER) <= 2147483647)
                          OR NOT ("QualityKey" <> '' AND "QualityKey" NOT GLOB '*[^0-9]*' AND length("QualityKey") <= 10
                            AND CAST("QualityKey" AS INTEGER) <= 2147483647))
                    + (SELECT COUNT(*) FROM "ExternalHoldingCatalogueId" WHERE "Provider" NOT IN ('tmdb', 'tvdb'))
                    + (SELECT COUNT(*) FROM "ExternalPendingAction"
                        WHERE "ActionKind" NOT IN ('unmonitor-movie', 'unmonitor-episode', 'unmonitor-season', 'unmonitor-series'))
                    + (SELECT COUNT(*) FROM "FeedEntryState" WHERE "SourceKind" <> 'snugshelf.youtube' OR length("ExternalId") > 32)
                    + (SELECT COUNT(*) FROM "FeedSource")
                    + (SELECT COUNT(*) FROM "FeedFollow")
                    + (SELECT COUNT(*) FROM "FeedEntry");
                DROP TABLE "NeutralCoreTablesDownGuard";
                """);

            migrationBuilder.CreateTable(
                name: "ArrInstance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ApiKeyEncrypted = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    BaseUrl = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    PathMappings = table.Column<string>(type: "TEXT", maxLength: 8000, nullable: false),
                    RemoveEntryAfterDelete = table.Column<bool>(type: "INTEGER", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false),
                    WebhookSecretHash = table.Column<string>(type: "TEXT", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArrInstance", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "YouTubeVideoState",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    PositionSeconds = table.Column<int>(type: "INTEGER", nullable: true),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    VideoId = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    WatchedAt = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_YouTubeVideoState", x => x.Id);
                    table.ForeignKey(
                        name: "FK_YouTubeVideoState_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ArrLibraryEntry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ArrInstanceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    EntryId = table.Column<int>(type: "INTEGER", nullable: false),
                    HeldSeasons = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 10, nullable: false),
                    QualityProfileId = table.Column<int>(type: "INTEGER", nullable: false),
                    SyncedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    TmdbId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    TvdbId = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArrLibraryEntry", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArrLibraryEntry_ArrInstance_ArrInstanceId",
                        column: x => x.ArrInstanceId,
                        principalTable: "ArrInstance",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ArrRequestTarget",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    AnimeQualityProfileId = table.Column<int>(type: "INTEGER", nullable: true),
                    AnimeRootFolderPath = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    AnimeTags = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    ArrInstanceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Is4K = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsDefault = table.Column<bool>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    MinimumAvailability = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    QualityProfileId = table.Column<int>(type: "INTEGER", nullable: false),
                    RootFolderPath = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    SearchOnAdd = table.Column<bool>(type: "INTEGER", nullable: false),
                    SeasonFolders = table.Column<bool>(type: "INTEGER", nullable: true),
                    SeriesType = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    TagRequestsWithUser = table.Column<bool>(type: "INTEGER", nullable: false),
                    Tags = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArrRequestTarget", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArrRequestTarget_ArrInstance_ArrInstanceId",
                        column: x => x.ArrInstanceId,
                        principalTable: "ArrInstance",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ArrUnmonitorPending",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ArrIds = table.Column<string>(type: "TEXT", maxLength: 20000, nullable: false),
                    ArrInstanceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Attempts = table.Column<int>(type: "INTEGER", nullable: false),
                    CandidateId = table.Column<Guid>(type: "TEXT", nullable: true),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    LibraryId = table.Column<Guid>(type: "TEXT", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArrUnmonitorPending", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArrUnmonitorPending_ArrInstance_ArrInstanceId",
                        column: x => x.ArrInstanceId,
                        principalTable: "ArrInstance",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ArrUnmonitorPending_CleanupCandidate_CandidateId",
                        column: x => x.CandidateId,
                        principalTable: "CleanupCandidate",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ArrUnmonitorPending_Library_LibraryId",
                        column: x => x.LibraryId,
                        principalTable: "Library",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.Sql("""
                INSERT INTO "ArrInstance" ("Id", "ApiKeyEncrypted", "BaseUrl", "CreatedAt", "Kind", "Name", "PathMappings", "RemoveEntryAfterDelete", "Version", "WebhookSecretHash")
                SELECT "Id", "SecretEncrypted", "BaseUrl", "CreatedAt", CASE "Kind" WHEN 'sonarr' THEN 'Sonarr' ELSE 'Radarr' END, "Name",
                    COALESCE(json_extract("Settings", '$.pathMappings'), '[]'),
                    COALESCE(json_extract("Settings", '$.removeEntryAfterDelete'), 0),
                    "Version", "WebhookSecretHash"
                FROM "ExternalService";

                INSERT INTO "ArrRequestTarget" ("Id", "AnimeQualityProfileId", "AnimeRootFolderPath", "AnimeTags", "ArrInstanceId", "CreatedAt", "Is4K",
                    "IsDefault", "Kind", "MinimumAvailability", "Name", "QualityProfileId", "RootFolderPath", "SearchOnAdd", "SeasonFolders", "SeriesType",
                    "TagRequestsWithUser", "Tags", "Version")
                SELECT "Id", json_extract("Settings", '$.animeQualityProfileId'), json_extract("Settings", '$.animeRootFolderPath'),
                    COALESCE(json_extract("Settings", '$.animeTags'), '[]'), "ServiceId", "CreatedAt", "Quality" = 'uhd', "IsDefault",
                    CASE "ContentKind" WHEN 'movie' THEN 'Radarr' ELSE 'Sonarr' END,
                    CASE json_extract("Settings", '$.minimumAvailability') WHEN 'announced' THEN 'Announced' WHEN 'inCinemas' THEN 'InCinemas' WHEN 'released' THEN 'Released' END,
                    "Name", json_extract("Settings", '$.qualityProfileId'), json_extract("Settings", '$.rootFolderPath'),
                    COALESCE(json_extract("Settings", '$.searchOnAdd'), 1), json_extract("Settings", '$.seasonFolders'),
                    CASE json_extract("Settings", '$.seriesType') WHEN 'standard' THEN 'Standard' WHEN 'daily' THEN 'Daily' WHEN 'anime' THEN 'Anime' END,
                    COALESCE(json_extract("Settings", '$.tagRequestsWithUser'), 0), COALESCE(json_extract("Settings", '$.tags'), '[]'), "Version"
                FROM "ExternalServiceTarget";

                INSERT INTO "ArrLibraryEntry" ("Id", "ArrInstanceId", "EntryId", "HeldSeasons", "Kind", "QualityProfileId", "SyncedAt", "TmdbId", "TvdbId")
                SELECT h."Id", h."ServiceId", CAST(h."ExternalEntryKey" AS INTEGER), h."HeldSeasons", CASE h."ContentKind" WHEN 'movie' THEN 'Movie' ELSE 'Show' END,
                    CAST(h."QualityKey" AS INTEGER), h."SyncedAt",
                    (SELECT c."Key" FROM "ExternalHoldingCatalogueId" AS c WHERE c."HoldingId" = h."Id" AND c."Provider" = 'tmdb'),
                    (SELECT c."Key" FROM "ExternalHoldingCatalogueId" AS c WHERE c."HoldingId" = h."Id" AND c."Provider" = 'tvdb')
                FROM "ExternalHolding" AS h;

                INSERT INTO "ArrUnmonitorPending" ("Id", "ArrIds", "ArrInstanceId", "Attempts", "CandidateId", "CreatedAt", "Kind", "LastError", "LibraryId")
                SELECT "Id", "Payload", "ServiceId", "Attempts", "CandidateId", "CreatedAt",
                    CASE "ActionKind" WHEN 'unmonitor-movie' THEN 'Movie' WHEN 'unmonitor-episode' THEN 'Episode' WHEN 'unmonitor-season' THEN 'Season' ELSE 'Series' END,
                    "LastError", "LibraryId"
                FROM "ExternalPendingAction";

                INSERT INTO "YouTubeVideoState" ("Id", "PositionSeconds", "UpdatedAt", "UserId", "VideoId", "WatchedAt")
                SELECT "Id", "PositionSeconds", "UpdatedAt", "UserId", "ExternalId", "WatchedAt"
                FROM "FeedEntryState";
                """);

            // MediaRequest is rebuilt by hand before the new tables go: dropping ExternalServiceTarget or ExternalService
            // would fire ON DELETE SET NULL on it (PRAGMA foreign_keys is a no-op inside the migration transaction).
            migrationBuilder.Sql("""
                CREATE TABLE "ef_temp_MediaRequest" (
                    "Id" TEXT NOT NULL CONSTRAINT "PK_MediaRequest" PRIMARY KEY,
                    "AiredEpisodes" TEXT NULL,
                    "AiredEpisodesAt" INTEGER NULL,
                    "AlternateIds" TEXT NULL,
                    "ArrEntryId" INTEGER NULL,
                    "ArrInstanceId" TEXT NULL,
                    "AvailableAt" INTEGER NULL,
                    "CatalogueKey" TEXT NOT NULL,
                    "CatalogueProvider" TEXT NOT NULL,
                    "CreatedAt" INTEGER NOT NULL,
                    "DecidedAt" INTEGER NULL,
                    "DecidedByUserId" TEXT NULL,
                    "DeclineReason" TEXT NULL,
                    "FailureCode" TEXT NULL,
                    "Is4K" INTEGER NOT NULL,
                    "Kind" TEXT NOT NULL,
                    "LastCheckedAt" INTEGER NULL,
                    "PosterPath" TEXT NULL,
                    "QualityProfileId" INTEGER NULL,
                    "RootFolderPath" TEXT NULL,
                    "Seasons" TEXT NULL,
                    "SentAt" INTEGER NULL,
                    "Status" TEXT NOT NULL,
                    "Tags" TEXT NULL,
                    "TargetId" TEXT NULL,
                    "Title" TEXT NOT NULL,
                    "UserId" TEXT NOT NULL,
                    "Version" INTEGER NOT NULL,
                    "Year" INTEGER NULL,
                    CONSTRAINT "FK_MediaRequest_ArrInstance_ArrInstanceId" FOREIGN KEY ("ArrInstanceId") REFERENCES "ArrInstance" ("Id") ON DELETE SET NULL,
                    CONSTRAINT "FK_MediaRequest_ArrRequestTarget_TargetId" FOREIGN KEY ("TargetId") REFERENCES "ArrRequestTarget" ("Id") ON DELETE SET NULL,
                    CONSTRAINT "FK_MediaRequest_User_DecidedByUserId" FOREIGN KEY ("DecidedByUserId") REFERENCES "User" ("Id") ON DELETE SET NULL,
                    CONSTRAINT "FK_MediaRequest_User_UserId" FOREIGN KEY ("UserId") REFERENCES "User" ("Id") ON DELETE CASCADE
                );

                INSERT INTO "ef_temp_MediaRequest" ("Id", "AiredEpisodes", "AiredEpisodesAt", "AlternateIds", "ArrEntryId", "ArrInstanceId", "AvailableAt",
                    "CatalogueKey", "CatalogueProvider", "CreatedAt", "DecidedAt", "DecidedByUserId", "DeclineReason", "FailureCode", "Is4K", "Kind",
                    "LastCheckedAt", "PosterPath", "QualityProfileId", "RootFolderPath", "Seasons", "SentAt", "Status", "Tags", "TargetId", "Title", "UserId",
                    "Version", "Year")
                SELECT "Id", "AiredEpisodes", "AiredEpisodesAt", "AlternateIds", CAST("ExternalEntryKey" AS INTEGER), "ServiceId", "AvailableAt",
                    "CatalogueKey", "CatalogueProvider", "CreatedAt", "DecidedAt", "DecidedByUserId", "DeclineReason", "FailureCode", "Is4K", "Kind",
                    "LastCheckedAt", "PosterPath", json_extract("TargetSettings", '$.qualityProfileId'), json_extract("TargetSettings", '$.rootFolderPath'),
                    "Seasons", "SentAt", "Status", json_extract("TargetSettings", '$.tags'), "TargetId", "Title", "UserId", "Version", "Year"
                FROM "MediaRequest";

                DROP TABLE "MediaRequest";

                ALTER TABLE "ef_temp_MediaRequest" RENAME TO "MediaRequest";

                CREATE INDEX "IX_MediaRequest_ArrInstanceId" ON "MediaRequest" ("ArrInstanceId");

                CREATE INDEX "IX_MediaRequest_DecidedByUserId" ON "MediaRequest" ("DecidedByUserId");

                CREATE INDEX "IX_MediaRequest_Kind_CatalogueProvider_CatalogueKey" ON "MediaRequest" ("Kind", "CatalogueProvider", "CatalogueKey");

                CREATE INDEX "IX_MediaRequest_Status" ON "MediaRequest" ("Status");

                CREATE INDEX "IX_MediaRequest_TargetId" ON "MediaRequest" ("TargetId");

                CREATE INDEX "IX_MediaRequest_UserId_CreatedAt" ON "MediaRequest" ("UserId", "CreatedAt");
                """);

            migrationBuilder.DropTable(
                name: "ExternalHoldingCatalogueId");

            migrationBuilder.DropTable(
                name: "ExternalPendingAction");

            migrationBuilder.DropTable(
                name: "ExternalServiceTarget");

            migrationBuilder.DropTable(
                name: "FeedEntry");

            migrationBuilder.DropTable(
                name: "FeedEntryState");

            migrationBuilder.DropTable(
                name: "FeedFollow");

            migrationBuilder.DropTable(
                name: "ExternalHolding");

            migrationBuilder.DropTable(
                name: "FeedSource");

            migrationBuilder.DropTable(
                name: "ExternalService");

            migrationBuilder.CreateIndex(
                name: "IX_ArrLibraryEntry_ArrInstanceId_EntryId",
                table: "ArrLibraryEntry",
                columns: new[] { "ArrInstanceId", "EntryId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArrLibraryEntry_Kind_TmdbId",
                table: "ArrLibraryEntry",
                columns: new[] { "Kind", "TmdbId" });

            migrationBuilder.CreateIndex(
                name: "IX_ArrLibraryEntry_Kind_TvdbId",
                table: "ArrLibraryEntry",
                columns: new[] { "Kind", "TvdbId" });

            migrationBuilder.CreateIndex(
                name: "IX_ArrRequestTarget_ArrInstanceId_Name",
                table: "ArrRequestTarget",
                columns: new[] { "ArrInstanceId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArrRequestTarget_DefaultPerKind",
                table: "ArrRequestTarget",
                columns: new[] { "Kind", "Is4K" },
                unique: true,
                filter: "\"IsDefault\"");

            migrationBuilder.CreateIndex(
                name: "IX_ArrUnmonitorPending_ArrInstanceId",
                table: "ArrUnmonitorPending",
                column: "ArrInstanceId");

            migrationBuilder.CreateIndex(
                name: "IX_ArrUnmonitorPending_CandidateId",
                table: "ArrUnmonitorPending",
                column: "CandidateId");

            migrationBuilder.CreateIndex(
                name: "IX_ArrUnmonitorPending_LibraryId",
                table: "ArrUnmonitorPending",
                column: "LibraryId");

            migrationBuilder.CreateIndex(
                name: "IX_YouTubeVideoState_UpdatedAt",
                table: "YouTubeVideoState",
                column: "UpdatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_YouTubeVideoState_UserId_VideoId",
                table: "YouTubeVideoState",
                columns: new[] { "UserId", "VideoId" },
                unique: true);
        }
    }
}
