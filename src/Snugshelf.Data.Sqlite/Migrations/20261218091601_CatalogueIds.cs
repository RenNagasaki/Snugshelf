using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class CatalogueIds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_WatchlistWish_Kind_TmdbId",
                table: "WatchlistWish");

            migrationBuilder.DropIndex(
                name: "IX_WatchlistWish_UserId_Kind_TmdbId",
                table: "WatchlistWish");

            migrationBuilder.DropIndex(
                name: "IX_UserNotification_TargetKind_TargetTmdbId",
                table: "UserNotification");

            migrationBuilder.DropIndex(
                name: "IX_Recommendation_OpenPerTitle",
                table: "Recommendation");

            migrationBuilder.DropIndex(
                name: "IX_Person_TmdbId",
                table: "Person");

            migrationBuilder.DropIndex(
                name: "IX_MediaRequest_Kind_TmdbId",
                table: "MediaRequest");

            migrationBuilder.DropIndex(
                name: "IX_Collection_TmdbId",
                table: "Collection");

            migrationBuilder.AddColumn<string>(
                name: "CatalogueProvider",
                table: "MediaRequest",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CatalogueKey",
                table: "MediaRequest",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CatalogueProvider",
                table: "WatchlistWish",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CatalogueKey",
                table: "WatchlistWish",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CatalogueProvider",
                table: "Recommendation",
                type: "TEXT",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CatalogueKey",
                table: "Recommendation",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "AlternateIds",
                table: "MediaRequest",
                type: "TEXT",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetCatalogueProvider",
                table: "UserNotification",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetCatalogueKey",
                table: "UserNotification",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderId",
                table: "Person",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderKey",
                table: "Person",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderId",
                table: "Collection",
                type: "TEXT",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderKey",
                table: "Collection",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.RenameColumn(
                name: "DiscoverSeenAt",
                table: "Person",
                newName: "CatalogueSeenAt");

            migrationBuilder.Sql("""
                UPDATE "MediaRequest" SET "CatalogueProvider" = 'tmdb', "CatalogueKey" = "TmdbId",
                    "AlternateIds" = CASE WHEN "TvdbId" IS NULL THEN NULL ELSE '{"tvdb":"' || "TvdbId" || '"}' END;
                UPDATE "WatchlistWish" SET "CatalogueProvider" = 'tmdb', "CatalogueKey" = "TmdbId";
                UPDATE "Recommendation" SET "CatalogueProvider" = 'tmdb', "CatalogueKey" = "TmdbId";
                UPDATE "UserNotification" SET "TargetCatalogueProvider" = 'tmdb', "TargetCatalogueKey" = "TargetTmdbId" WHERE "TargetTmdbId" IS NOT NULL;
                UPDATE "Person" SET "ProviderId" = 'tmdb', "ProviderKey" = "TmdbId" WHERE "TmdbId" IS NOT NULL;
                UPDATE "Collection" SET "ProviderId" = 'tmdb', "ProviderKey" = "TmdbId" WHERE "Kind" = 'Tmdb' AND "TmdbId" IS NOT NULL;
                UPDATE "Collection" SET "Kind" = 'Provider' WHERE "Kind" = 'Tmdb';
                """);

            migrationBuilder.DropColumn(
                name: "TmdbId",
                table: "MediaRequest");

            migrationBuilder.DropColumn(
                name: "TmdbId",
                table: "WatchlistWish");

            migrationBuilder.DropColumn(
                name: "TmdbId",
                table: "Recommendation");

            migrationBuilder.DropColumn(
                name: "TvdbId",
                table: "MediaRequest");

            migrationBuilder.DropColumn(
                name: "TargetTmdbId",
                table: "UserNotification");

            migrationBuilder.DropColumn(
                name: "TmdbId",
                table: "Person");

            migrationBuilder.DropColumn(
                name: "TmdbId",
                table: "Collection");

            migrationBuilder.AlterColumn<string>(
                name: "Kind",
                table: "Collection",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "Provider",
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 16,
                oldDefaultValue: "Tmdb");

            // Native ALTER TABLE: an EF table rebuild of Item would drop the Item_Search_* full-text triggers.
            migrationBuilder.Sql("""
                ALTER TABLE "Item" ADD COLUMN "AddedAtProvider" TEXT NULL;
                ALTER TABLE "Item" RENAME COLUMN "MatchQuery" TO "MatchKey";
                """);

            migrationBuilder.Sql("""
                UPDATE "Item" SET "AddedAtSource" = 'Provider', "AddedAtProvider" = 'snugshelf.arr', "UpdatedAt" = CAST((julianday('now') - 1721425.5) * 86400000000 AS INTEGER) * 10 WHERE "AddedAtSource" = 'Arr';
                UPDATE "Item" SET "AddedAtSource" = 'Provider', "AddedAtProvider" = 'snugshelf.nfo', "UpdatedAt" = CAST((julianday('now') - 1721425.5) * 86400000000 AS INTEGER) * 10 WHERE "AddedAtSource" = 'Nfo';
                """);

            migrationBuilder.CreateIndex(
                name: "IX_WatchlistWish_Kind_CatalogueProvider_CatalogueKey",
                table: "WatchlistWish",
                columns: new[] { "Kind", "CatalogueProvider", "CatalogueKey" });

            migrationBuilder.CreateIndex(
                name: "IX_WatchlistWish_UserId_Kind_CatalogueProvider_CatalogueKey",
                table: "WatchlistWish",
                columns: new[] { "UserId", "Kind", "CatalogueProvider", "CatalogueKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserNotification_TargetKind_TargetCatalogueProvider_TargetCatalogueKey",
                table: "UserNotification",
                columns: new[] { "TargetKind", "TargetCatalogueProvider", "TargetCatalogueKey" });

            migrationBuilder.CreateIndex(
                name: "IX_Recommendation_OpenPerTitle",
                table: "Recommendation",
                columns: new[] { "FromUserId", "ToUserId", "Kind", "CatalogueProvider", "CatalogueKey" },
                unique: true,
                filter: "\"DismissedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Person_ProviderId_ProviderKey",
                table: "Person",
                columns: new[] { "ProviderId", "ProviderKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MediaRequest_Kind_CatalogueProvider_CatalogueKey",
                table: "MediaRequest",
                columns: new[] { "Kind", "CatalogueProvider", "CatalogueKey" });

            migrationBuilder.CreateIndex(
                name: "IX_Collection_ProviderId_ProviderKey",
                table: "Collection",
                columns: new[] { "ProviderId", "ProviderKey" },
                unique: true,
                filter: "\"Kind\" = 'Provider'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE TEMP TABLE "CatalogueIdsDownGuard" ("Foreign" INTEGER NOT NULL CHECK ("Foreign" = 0));
                INSERT INTO "CatalogueIdsDownGuard" ("Foreign")
                SELECT (SELECT COUNT(*) FROM "MediaRequest" WHERE "CatalogueProvider" <> 'tmdb')
                    + (SELECT COUNT(*) FROM "WatchlistWish" WHERE "CatalogueProvider" <> 'tmdb')
                    + (SELECT COUNT(*) FROM "Recommendation" WHERE "CatalogueProvider" <> 'tmdb')
                    + (SELECT COUNT(*) FROM "UserNotification" WHERE "TargetCatalogueProvider" <> 'tmdb')
                    + (SELECT COUNT(*) FROM "Person" WHERE "ProviderId" <> 'tmdb')
                    + (SELECT COUNT(*) FROM "Collection" WHERE "ProviderId" <> 'tmdb')
                    + (SELECT COUNT(*) FROM "Item" WHERE "AddedAtProvider" NOT IN ('snugshelf.arr', 'snugshelf.nfo'));
                DROP TABLE "CatalogueIdsDownGuard";
                """);

            migrationBuilder.DropIndex(
                name: "IX_WatchlistWish_Kind_CatalogueProvider_CatalogueKey",
                table: "WatchlistWish");

            migrationBuilder.DropIndex(
                name: "IX_WatchlistWish_UserId_Kind_CatalogueProvider_CatalogueKey",
                table: "WatchlistWish");

            migrationBuilder.DropIndex(
                name: "IX_UserNotification_TargetKind_TargetCatalogueProvider_TargetCatalogueKey",
                table: "UserNotification");

            migrationBuilder.DropIndex(
                name: "IX_Recommendation_OpenPerTitle",
                table: "Recommendation");

            migrationBuilder.DropIndex(
                name: "IX_Person_ProviderId_ProviderKey",
                table: "Person");

            migrationBuilder.DropIndex(
                name: "IX_MediaRequest_Kind_CatalogueProvider_CatalogueKey",
                table: "MediaRequest");

            migrationBuilder.DropIndex(
                name: "IX_Collection_ProviderId_ProviderKey",
                table: "Collection");

            migrationBuilder.AddColumn<string>(
                name: "TmdbId",
                table: "MediaRequest",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "TmdbId",
                table: "WatchlistWish",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "TmdbId",
                table: "Recommendation",
                type: "TEXT",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "TvdbId",
                table: "MediaRequest",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetTmdbId",
                table: "UserNotification",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TmdbId",
                table: "Person",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TmdbId",
                table: "Collection",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.RenameColumn(
                name: "CatalogueSeenAt",
                table: "Person",
                newName: "DiscoverSeenAt");

            migrationBuilder.Sql("""
                UPDATE "MediaRequest" SET "TmdbId" = "CatalogueKey", "TvdbId" = json_extract("AlternateIds", '$.tvdb');
                UPDATE "WatchlistWish" SET "TmdbId" = "CatalogueKey";
                UPDATE "Recommendation" SET "TmdbId" = "CatalogueKey";
                UPDATE "UserNotification" SET "TargetTmdbId" = "TargetCatalogueKey";
                UPDATE "Person" SET "TmdbId" = "ProviderKey";
                UPDATE "Collection" SET "TmdbId" = "ProviderKey", "Kind" = 'Tmdb' WHERE "Kind" = 'Provider';
                """);

            migrationBuilder.DropColumn(
                name: "CatalogueProvider",
                table: "MediaRequest");

            migrationBuilder.DropColumn(
                name: "CatalogueKey",
                table: "MediaRequest");

            migrationBuilder.DropColumn(
                name: "CatalogueProvider",
                table: "WatchlistWish");

            migrationBuilder.DropColumn(
                name: "CatalogueKey",
                table: "WatchlistWish");

            migrationBuilder.DropColumn(
                name: "CatalogueProvider",
                table: "Recommendation");

            migrationBuilder.DropColumn(
                name: "CatalogueKey",
                table: "Recommendation");

            migrationBuilder.DropColumn(
                name: "AlternateIds",
                table: "MediaRequest");

            migrationBuilder.DropColumn(
                name: "TargetCatalogueProvider",
                table: "UserNotification");

            migrationBuilder.DropColumn(
                name: "TargetCatalogueKey",
                table: "UserNotification");

            migrationBuilder.DropColumn(
                name: "ProviderId",
                table: "Person");

            migrationBuilder.DropColumn(
                name: "ProviderKey",
                table: "Person");

            migrationBuilder.DropColumn(
                name: "ProviderId",
                table: "Collection");

            migrationBuilder.DropColumn(
                name: "ProviderKey",
                table: "Collection");

            migrationBuilder.AlterColumn<string>(
                name: "Kind",
                table: "Collection",
                type: "TEXT",
                maxLength: 16,
                nullable: false,
                defaultValue: "Tmdb",
                oldClrType: typeof(string),
                oldType: "TEXT",
                oldMaxLength: 16,
                oldDefaultValue: "Provider");

            migrationBuilder.Sql("""
                UPDATE "Item" SET "AddedAtSource" = 'Arr', "UpdatedAt" = CAST((julianday('now') - 1721425.5) * 86400000000 AS INTEGER) * 10 WHERE "AddedAtSource" = 'Provider' AND "AddedAtProvider" = 'snugshelf.arr';
                UPDATE "Item" SET "AddedAtSource" = 'Nfo', "UpdatedAt" = CAST((julianday('now') - 1721425.5) * 86400000000 AS INTEGER) * 10 WHERE "AddedAtSource" = 'Provider' AND "AddedAtProvider" = 'snugshelf.nfo';
                """);

            migrationBuilder.Sql("""
                ALTER TABLE "Item" DROP COLUMN "AddedAtProvider";
                ALTER TABLE "Item" RENAME COLUMN "MatchKey" TO "MatchQuery";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_WatchlistWish_Kind_TmdbId",
                table: "WatchlistWish",
                columns: new[] { "Kind", "TmdbId" });

            migrationBuilder.CreateIndex(
                name: "IX_WatchlistWish_UserId_Kind_TmdbId",
                table: "WatchlistWish",
                columns: new[] { "UserId", "Kind", "TmdbId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserNotification_TargetKind_TargetTmdbId",
                table: "UserNotification",
                columns: new[] { "TargetKind", "TargetTmdbId" });

            migrationBuilder.CreateIndex(
                name: "IX_Recommendation_OpenPerTitle",
                table: "Recommendation",
                columns: new[] { "FromUserId", "ToUserId", "Kind", "TmdbId" },
                unique: true,
                filter: "\"DismissedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Person_TmdbId",
                table: "Person",
                column: "TmdbId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MediaRequest_Kind_TmdbId",
                table: "MediaRequest",
                columns: new[] { "Kind", "TmdbId" });

            migrationBuilder.CreateIndex(
                name: "IX_Collection_TmdbId",
                table: "Collection",
                column: "TmdbId",
                unique: true,
                filter: "\"Kind\" = 'Tmdb'");
        }
    }
}
