using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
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
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CatalogueKey",
                table: "MediaRequest",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CatalogueProvider",
                table: "WatchlistWish",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CatalogueKey",
                table: "WatchlistWish",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CatalogueProvider",
                table: "Recommendation",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "CatalogueKey",
                table: "Recommendation",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "AlternateIds",
                table: "MediaRequest",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetCatalogueProvider",
                table: "UserNotification",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetCatalogueKey",
                table: "UserNotification",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderId",
                table: "Person",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderKey",
                table: "Person",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderId",
                table: "Collection",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProviderKey",
                table: "Collection",
                type: "character varying(200)",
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
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Provider",
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16,
                oldDefaultValue: "Tmdb");

            migrationBuilder.AddColumn<string>(
                name: "AddedAtProvider",
                table: "Item",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.RenameColumn(
                name: "MatchQuery",
                table: "Item",
                newName: "MatchKey");

            migrationBuilder.Sql("""
                UPDATE "Item" SET "AddedAtSource" = 'Provider', "AddedAtProvider" = 'snugshelf.arr', "UpdatedAt" = now() WHERE "AddedAtSource" = 'Arr';
                UPDATE "Item" SET "AddedAtSource" = 'Provider', "AddedAtProvider" = 'snugshelf.nfo', "UpdatedAt" = now() WHERE "AddedAtSource" = 'Nfo';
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
                name: "IX_UserNotification_TargetKind_TargetCatalogueProvider_TargetC~",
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
                DO $$
                BEGIN
                  IF EXISTS (SELECT 1 FROM "MediaRequest" WHERE "CatalogueProvider" <> 'tmdb')
                    OR EXISTS (SELECT 1 FROM "WatchlistWish" WHERE "CatalogueProvider" <> 'tmdb')
                    OR EXISTS (SELECT 1 FROM "Recommendation" WHERE "CatalogueProvider" <> 'tmdb')
                    OR EXISTS (SELECT 1 FROM "UserNotification" WHERE "TargetCatalogueProvider" <> 'tmdb')
                    OR EXISTS (SELECT 1 FROM "Person" WHERE "ProviderId" <> 'tmdb')
                    OR EXISTS (SELECT 1 FROM "Collection" WHERE "ProviderId" <> 'tmdb')
                    OR EXISTS (SELECT 1 FROM "Item" WHERE "AddedAtProvider" NOT IN ('snugshelf.arr', 'snugshelf.nfo')) THEN
                    RAISE EXCEPTION 'CatalogueIds cannot be reverted: rows name a catalogue provider other than tmdb or an added-at provider other than snugshelf.arr and snugshelf.nfo';
                  END IF;
                END $$;
                """);

            migrationBuilder.DropIndex(
                name: "IX_WatchlistWish_Kind_CatalogueProvider_CatalogueKey",
                table: "WatchlistWish");

            migrationBuilder.DropIndex(
                name: "IX_WatchlistWish_UserId_Kind_CatalogueProvider_CatalogueKey",
                table: "WatchlistWish");

            migrationBuilder.DropIndex(
                name: "IX_UserNotification_TargetKind_TargetCatalogueProvider_TargetC~",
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
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "TmdbId",
                table: "WatchlistWish",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "TmdbId",
                table: "Recommendation",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "TvdbId",
                table: "MediaRequest",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetTmdbId",
                table: "UserNotification",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TmdbId",
                table: "Person",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TmdbId",
                table: "Collection",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.RenameColumn(
                name: "CatalogueSeenAt",
                table: "Person",
                newName: "DiscoverSeenAt");

            migrationBuilder.Sql("""
                UPDATE "MediaRequest" SET "TmdbId" = "CatalogueKey", "TvdbId" = "AlternateIds"::jsonb ->> 'tvdb';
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
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Tmdb",
                oldClrType: typeof(string),
                oldType: "character varying(16)",
                oldMaxLength: 16,
                oldDefaultValue: "Provider");

            migrationBuilder.Sql("""
                UPDATE "Item" SET "AddedAtSource" = 'Arr', "UpdatedAt" = now() WHERE "AddedAtSource" = 'Provider' AND "AddedAtProvider" = 'snugshelf.arr';
                UPDATE "Item" SET "AddedAtSource" = 'Nfo', "UpdatedAt" = now() WHERE "AddedAtSource" = 'Provider' AND "AddedAtProvider" = 'snugshelf.nfo';
                """);

            migrationBuilder.DropColumn(
                name: "AddedAtProvider",
                table: "Item");

            migrationBuilder.RenameColumn(
                name: "MatchKey",
                table: "Item",
                newName: "MatchQuery");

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
