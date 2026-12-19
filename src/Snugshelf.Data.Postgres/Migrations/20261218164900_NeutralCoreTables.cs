using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class NeutralCoreTables : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_MediaRequest_ArrInstance_ArrInstanceId",
                table: "MediaRequest");

            migrationBuilder.DropForeignKey(
                name: "FK_MediaRequest_ArrRequestTarget_TargetId",
                table: "MediaRequest");

            migrationBuilder.AddColumn<string>(
                name: "ExternalEntryKey",
                table: "MediaRequest",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetSettings",
                table: "MediaRequest",
                type: "character varying(8000)",
                maxLength: 8000,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ExternalService",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AddonId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    BaseUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    SecretEncrypted = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    Settings = table.Column<string>(type: "character varying(16000)", maxLength: 16000, nullable: false),
                    WebhookSecretHash = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalService", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FeedEntryState",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceKind = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ExternalId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    WatchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PositionSeconds = table.Column<int>(type: "integer", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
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
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AddonId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ExternalId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Title = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    ThumbnailUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    FetchState = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: true),
                    LastFetchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FailedRuns = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FeedSource", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ExternalHolding",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ServiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExternalEntryKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    ContentKind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    QualityKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    HeldSeasons = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    SyncedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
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
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ServiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ActionKind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Payload = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false),
                    LibraryId = table.Column<Guid>(type: "uuid", nullable: true),
                    CandidateId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastError = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true)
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
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ServiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ContentKind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Quality = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    IsDefault = table.Column<bool>(type: "boolean", nullable: false),
                    Settings = table.Column<string>(type: "character varying(16000)", maxLength: 16000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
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
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FeedSourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExternalId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Title = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ThumbnailUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    FetchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UnavailableAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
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
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    LibraryId = table.Column<Guid>(type: "uuid", nullable: false),
                    FeedSourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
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
                    HoldingId = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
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

            // Ids are kept, so the webhook URL /hooks/arr/{id} configured in Sonarr and Radarr keeps working. Settings JSON is
            // compared parsed by the readers (ArrSettingsJson), so the text form of json_build_object is fine.
            migrationBuilder.Sql("""
                INSERT INTO "ExternalService" ("Id", "AddonId", "Kind", "Name", "BaseUrl", "SecretEncrypted", "Settings", "WebhookSecretHash", "CreatedAt", "Version")
                SELECT "Id", 'snugshelf.arr', lower("Kind"), "Name", "BaseUrl", "ApiKeyEncrypted",
                    json_build_object('pathMappings', "PathMappings"::json, 'removeEntryAfterDelete', "RemoveEntryAfterDelete")::text,
                    "WebhookSecretHash", "CreatedAt", "Version"
                FROM "ArrInstance";

                INSERT INTO "ExternalServiceTarget" ("Id", "ServiceId", "ContentKind", "Name", "Quality", "IsDefault", "Settings", "CreatedAt", "Version")
                SELECT "Id", "ArrInstanceId", CASE "Kind" WHEN 'Radarr' THEN 'movie' ELSE 'series' END, "Name",
                    CASE WHEN "Is4K" THEN 'uhd' ELSE 'standard' END, "IsDefault",
                    json_strip_nulls(json_build_object(
                        'qualityProfileId', "QualityProfileId",
                        'rootFolderPath', "RootFolderPath",
                        'tags', "Tags"::json,
                        'minimumAvailability', CASE "MinimumAvailability" WHEN 'Announced' THEN 'announced' WHEN 'InCinemas' THEN 'inCinemas' WHEN 'Released' THEN 'released' END,
                        'seriesType', CASE "SeriesType" WHEN 'Standard' THEN 'standard' WHEN 'Daily' THEN 'daily' WHEN 'Anime' THEN 'anime' END,
                        'seasonFolders', "SeasonFolders",
                        'animeQualityProfileId', "AnimeQualityProfileId",
                        'animeRootFolderPath', "AnimeRootFolderPath",
                        'animeTags', "AnimeTags"::json,
                        'searchOnAdd', "SearchOnAdd",
                        'tagRequestsWithUser', "TagRequestsWithUser"))::text,
                    "CreatedAt", "Version"
                FROM "ArrRequestTarget";

                INSERT INTO "ExternalHolding" ("Id", "ServiceId", "ExternalEntryKey", "ContentKind", "QualityKey", "HeldSeasons", "SyncedAt")
                SELECT "Id", "ArrInstanceId", "EntryId"::text, CASE "Kind" WHEN 'Movie' THEN 'movie' ELSE 'series' END, "QualityProfileId"::text,
                    "HeldSeasons", "SyncedAt"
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

                UPDATE "MediaRequest" SET
                    "ExternalEntryKey" = "ArrEntryId"::text,
                    "TargetSettings" = CASE WHEN "QualityProfileId" IS NULL AND "RootFolderPath" IS NULL AND "Tags" IS NULL THEN NULL
                        ELSE json_strip_nulls(json_build_object('qualityProfileId', "QualityProfileId", 'rootFolderPath', "RootFolderPath", 'tags', "Tags"::json))::text END;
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

            migrationBuilder.DropColumn(
                name: "ArrEntryId",
                table: "MediaRequest");

            migrationBuilder.DropColumn(
                name: "QualityProfileId",
                table: "MediaRequest");

            migrationBuilder.DropColumn(
                name: "RootFolderPath",
                table: "MediaRequest");

            migrationBuilder.DropColumn(
                name: "Tags",
                table: "MediaRequest");

            migrationBuilder.RenameColumn(
                name: "ArrInstanceId",
                table: "MediaRequest",
                newName: "ServiceId");

            migrationBuilder.RenameIndex(
                name: "IX_MediaRequest_ArrInstanceId",
                table: "MediaRequest",
                newName: "IX_MediaRequest_ServiceId");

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

            migrationBuilder.AddForeignKey(
                name: "FK_MediaRequest_ExternalServiceTarget_TargetId",
                table: "MediaRequest",
                column: "TargetId",
                principalTable: "ExternalServiceTarget",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_MediaRequest_ExternalService_ServiceId",
                table: "MediaRequest",
                column: "ServiceId",
                principalTable: "ExternalService",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Refuses before any change when a row cannot be represented in the old *arr and YouTube tables (another addon,
            // kind, quality or source kind, settings the old columns cannot hold, a non-numeric *arr key, any feed row).
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                  IF EXISTS (SELECT 1 FROM "ExternalService"
                        WHERE "AddonId" <> 'snugshelf.arr' OR "Kind" NOT IN ('sonarr', 'radarr')
                          OR length(("Settings"::json -> 'pathMappings')::text) > 8000)
                    OR EXISTS (SELECT 1 FROM "ExternalService" AS s, json_object_keys(s."Settings"::json) AS k
                        WHERE k NOT IN ('pathMappings', 'removeEntryAfterDelete'))
                    OR EXISTS (SELECT 1 FROM "ExternalServiceTarget"
                        WHERE "ContentKind" NOT IN ('movie', 'series') OR "Quality" NOT IN ('standard', 'uhd')
                          OR json_typeof("Settings"::json -> 'qualityProfileId') IS DISTINCT FROM 'number'
                          OR json_typeof("Settings"::json -> 'rootFolderPath') IS DISTINCT FROM 'string'
                          OR length("Settings"::json ->> 'rootFolderPath') > 2048
                          OR length("Settings"::json ->> 'animeRootFolderPath') > 2048
                          OR length(("Settings"::json -> 'tags')::text) > 4000
                          OR length(("Settings"::json -> 'animeTags')::text) > 4000
                          OR ("Settings"::json ->> 'minimumAvailability') NOT IN ('announced', 'inCinemas', 'released')
                          OR ("Settings"::json ->> 'seriesType') NOT IN ('standard', 'daily', 'anime'))
                    OR EXISTS (SELECT 1 FROM "ExternalServiceTarget" AS t, json_object_keys(t."Settings"::json) AS k
                        WHERE k NOT IN ('qualityProfileId', 'rootFolderPath', 'tags', 'minimumAvailability', 'seriesType', 'seasonFolders',
                          'animeQualityProfileId', 'animeRootFolderPath', 'animeTags', 'searchOnAdd', 'tagRequestsWithUser'))
                    OR EXISTS (SELECT 1 FROM "MediaRequest"
                        WHERE length("TargetSettings"::json ->> 'rootFolderPath') > 2048
                          OR length(("TargetSettings"::json -> 'tags')::text) > 4000
                          OR CASE WHEN "ExternalEntryKey" IS NULL THEN false
                                  WHEN "ExternalEntryKey" ~ '^[0-9]{1,10}$' THEN "ExternalEntryKey"::bigint > 2147483647
                                  ELSE true END)
                    OR EXISTS (SELECT 1 FROM "MediaRequest" AS r, json_object_keys(r."TargetSettings"::json) AS k
                        WHERE k NOT IN ('qualityProfileId', 'rootFolderPath', 'tags'))
                    OR EXISTS (SELECT 1 FROM "ExternalHolding"
                        WHERE "ContentKind" NOT IN ('movie', 'series')
                          OR CASE WHEN "ExternalEntryKey" ~ '^[0-9]{1,10}$' THEN "ExternalEntryKey"::bigint > 2147483647 ELSE true END
                          OR CASE WHEN "QualityKey" ~ '^[0-9]{1,10}$' THEN "QualityKey"::bigint > 2147483647 ELSE true END)
                    OR EXISTS (SELECT 1 FROM "ExternalHoldingCatalogueId" WHERE "Provider" NOT IN ('tmdb', 'tvdb'))
                    OR EXISTS (SELECT 1 FROM "ExternalPendingAction"
                        WHERE "ActionKind" NOT IN ('unmonitor-movie', 'unmonitor-episode', 'unmonitor-season', 'unmonitor-series'))
                    OR EXISTS (SELECT 1 FROM "FeedEntryState" WHERE "SourceKind" <> 'snugshelf.youtube' OR length("ExternalId") > 32)
                    OR EXISTS (SELECT 1 FROM "FeedSource")
                    OR EXISTS (SELECT 1 FROM "FeedFollow")
                    OR EXISTS (SELECT 1 FROM "FeedEntry") THEN
                    RAISE EXCEPTION 'NeutralCoreTables cannot be reverted: rows of the neutral service or feed tables cannot be represented in the old *arr and YouTube tables';
                  END IF;
                END $$;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_MediaRequest_ExternalServiceTarget_TargetId",
                table: "MediaRequest");

            migrationBuilder.DropForeignKey(
                name: "FK_MediaRequest_ExternalService_ServiceId",
                table: "MediaRequest");

            migrationBuilder.AddColumn<int>(
                name: "ArrEntryId",
                table: "MediaRequest",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "QualityProfileId",
                table: "MediaRequest",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RootFolderPath",
                table: "MediaRequest",
                type: "character varying(2048)",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Tags",
                table: "MediaRequest",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.RenameColumn(
                name: "ServiceId",
                table: "MediaRequest",
                newName: "ArrInstanceId");

            migrationBuilder.RenameIndex(
                name: "IX_MediaRequest_ServiceId",
                table: "MediaRequest",
                newName: "IX_MediaRequest_ArrInstanceId");

            migrationBuilder.CreateTable(
                name: "ArrInstance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ApiKeyEncrypted = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    BaseUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    PathMappings = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    RemoveEntryAfterDelete = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    WebhookSecretHash = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArrInstance", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "YouTubeVideoState",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PositionSeconds = table.Column<int>(type: "integer", nullable: true),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    VideoId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    WatchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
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
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    EntryId = table.Column<int>(type: "integer", nullable: false),
                    HeldSeasons = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    QualityProfileId = table.Column<int>(type: "integer", nullable: false),
                    SyncedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TmdbId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    TvdbId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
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
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AnimeQualityProfileId = table.Column<int>(type: "integer", nullable: true),
                    AnimeRootFolderPath = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    AnimeTags = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    ArrInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Is4K = table.Column<bool>(type: "boolean", nullable: false),
                    IsDefault = table.Column<bool>(type: "boolean", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    MinimumAvailability = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    QualityProfileId = table.Column<int>(type: "integer", nullable: false),
                    RootFolderPath = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    SearchOnAdd = table.Column<bool>(type: "boolean", nullable: false),
                    SeasonFolders = table.Column<bool>(type: "boolean", nullable: true),
                    SeriesType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    TagRequestsWithUser = table.Column<bool>(type: "boolean", nullable: false),
                    Tags = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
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
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrIds = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false),
                    ArrInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    CandidateId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    LastError = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    LibraryId = table.Column<Guid>(type: "uuid", nullable: true)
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
                    COALESCE(("Settings"::json -> 'pathMappings')::text, '[]'),
                    COALESCE(("Settings"::json ->> 'removeEntryAfterDelete')::boolean, false),
                    "Version", "WebhookSecretHash"
                FROM "ExternalService";

                INSERT INTO "ArrRequestTarget" ("Id", "AnimeQualityProfileId", "AnimeRootFolderPath", "AnimeTags", "ArrInstanceId", "CreatedAt", "Is4K",
                    "IsDefault", "Kind", "MinimumAvailability", "Name", "QualityProfileId", "RootFolderPath", "SearchOnAdd", "SeasonFolders", "SeriesType",
                    "TagRequestsWithUser", "Tags", "Version")
                SELECT t."Id", (j.s ->> 'animeQualityProfileId')::int, j.s ->> 'animeRootFolderPath', COALESCE((j.s -> 'animeTags')::text, '[]'),
                    t."ServiceId", t."CreatedAt", t."Quality" = 'uhd', t."IsDefault", CASE t."ContentKind" WHEN 'movie' THEN 'Radarr' ELSE 'Sonarr' END,
                    CASE j.s ->> 'minimumAvailability' WHEN 'announced' THEN 'Announced' WHEN 'inCinemas' THEN 'InCinemas' WHEN 'released' THEN 'Released' END,
                    t."Name", (j.s ->> 'qualityProfileId')::int, j.s ->> 'rootFolderPath', COALESCE((j.s ->> 'searchOnAdd')::boolean, true),
                    (j.s ->> 'seasonFolders')::boolean,
                    CASE j.s ->> 'seriesType' WHEN 'standard' THEN 'Standard' WHEN 'daily' THEN 'Daily' WHEN 'anime' THEN 'Anime' END,
                    COALESCE((j.s ->> 'tagRequestsWithUser')::boolean, false), COALESCE((j.s -> 'tags')::text, '[]'), t."Version"
                FROM "ExternalServiceTarget" AS t CROSS JOIN LATERAL (SELECT t."Settings"::json AS s) AS j;

                INSERT INTO "ArrLibraryEntry" ("Id", "ArrInstanceId", "EntryId", "HeldSeasons", "Kind", "QualityProfileId", "SyncedAt", "TmdbId", "TvdbId")
                SELECT h."Id", h."ServiceId", h."ExternalEntryKey"::int, h."HeldSeasons", CASE h."ContentKind" WHEN 'movie' THEN 'Movie' ELSE 'Show' END,
                    h."QualityKey"::int, h."SyncedAt",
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

                UPDATE "MediaRequest" SET
                    "ArrEntryId" = "ExternalEntryKey"::int,
                    "QualityProfileId" = ("TargetSettings"::json ->> 'qualityProfileId')::int,
                    "RootFolderPath" = "TargetSettings"::json ->> 'rootFolderPath',
                    "Tags" = ("TargetSettings"::json -> 'tags')::text;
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

            migrationBuilder.DropColumn(
                name: "ExternalEntryKey",
                table: "MediaRequest");

            migrationBuilder.DropColumn(
                name: "TargetSettings",
                table: "MediaRequest");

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

            migrationBuilder.AddForeignKey(
                name: "FK_MediaRequest_ArrInstance_ArrInstanceId",
                table: "MediaRequest",
                column: "ArrInstanceId",
                principalTable: "ArrInstance",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_MediaRequest_ArrRequestTarget_TargetId",
                table: "MediaRequest",
                column: "TargetId",
                principalTable: "ArrRequestTarget",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
