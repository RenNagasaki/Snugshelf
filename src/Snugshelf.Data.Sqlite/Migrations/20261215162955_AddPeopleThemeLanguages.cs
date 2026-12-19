using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddPeopleThemeLanguages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ThemeOwnLanguage",
                table: "User",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "PhotoBlurHash",
                table: "Person",
                type: "TEXT",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PhotoPath",
                table: "Person",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OriginalLanguage",
                table: "Item",
                type: "TEXT",
                maxLength: 2,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ItemTheme",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Language = table.Column<string>(type: "TEXT", maxLength: 2, nullable: true),
                    State = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    SourceName = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Path = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    Size = table.Column<long>(type: "INTEGER", nullable: true),
                    UpdatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ItemTheme", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ItemTheme_Item_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Item",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ItemTheme_ItemId",
                table: "ItemTheme",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_ItemTheme_Language",
                table: "ItemTheme",
                columns: new[] { "ItemId", "Language", "SourceName" },
                unique: true,
                filter: "\"Language\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ItemTheme_NoLanguage",
                table: "ItemTheme",
                columns: new[] { "ItemId", "SourceName" },
                unique: true,
                filter: "\"Language\" IS NULL");

            // D125 kept one theme per item on the item; it becomes its language-less row, the item id as row id.
            migrationBuilder.Sql("""
                INSERT INTO "ItemTheme" ("Id", "ItemId", "Language", "State", "SourceName", "Path", "Size", "UpdatedAt")
                SELECT "Id", "Id", NULL, "ThemeSource",
                    CASE "ThemeSource" WHEN 'Local' THEN 'local' ELSE 'snugshelf:tvthemes' END,
                    "ThemePath", "ThemeSize", COALESCE("ThemeUpdatedAt", "UpdatedAt")
                FROM "Item"
                WHERE "ThemeSource" IS NOT NULL AND "ThemePath" IS NOT NULL;
                """);

            // EF would rebuild Item (dropping its search triggers) and User at the end of the migration, after every data
            // step; native DROP/ADD COLUMN needs no rebuild. No API ever wrote Locale: every user starts unset (D162).
            migrationBuilder.Sql("""
                ALTER TABLE "Item" DROP COLUMN "ThemePath";
                ALTER TABLE "Item" DROP COLUMN "ThemeSize";
                ALTER TABLE "Item" DROP COLUMN "ThemeSource";
                ALTER TABLE "Item" DROP COLUMN "ThemeUpdatedAt";
                ALTER TABLE "User" DROP COLUMN "Locale";
                ALTER TABLE "User" ADD COLUMN "Locale" TEXT NULL;
                """);

            migrationBuilder.UpdateData(
                table: "User",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-00000000de1e"),
                columns: new[] { "Locale", "ThemeOwnLanguage" },
                values: new object[] { null, false });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ThemePath",
                table: "Item",
                type: "TEXT",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ThemeSize",
                table: "Item",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ThemeSource",
                table: "Item",
                type: "TEXT",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ThemeUpdatedAt",
                table: "Item",
                type: "INTEGER",
                nullable: true);

            // Only the language-less local or tvthemes row fits the old columns, local first (D125).
            migrationBuilder.Sql("""
                UPDATE "Item" SET "ThemeSource" = t."State", "ThemePath" = t."Path", "ThemeSize" = t."Size", "ThemeUpdatedAt" = t."UpdatedAt"
                FROM "ItemTheme" AS t
                WHERE t."ItemId" = "Item"."Id" AND t."Id" = (
                    SELECT c."Id" FROM "ItemTheme" AS c
                    WHERE c."ItemId" = "Item"."Id" AND c."Language" IS NULL AND c."SourceName" IN ('local', 'snugshelf:tvthemes')
                    ORDER BY CASE c."SourceName" WHEN 'local' THEN 0 ELSE 1 END
                    LIMIT 1);
                UPDATE "User" SET "Locale" = 'en' WHERE "Locale" IS NULL;
                """);

            migrationBuilder.DropTable(
                name: "ItemTheme");

            // Native column changes instead of EF table rebuilds, which would drop the search triggers on Item.
            migrationBuilder.Sql("""
                ALTER TABLE "User" DROP COLUMN "ThemeOwnLanguage";
                ALTER TABLE "Person" DROP COLUMN "PhotoBlurHash";
                ALTER TABLE "Person" DROP COLUMN "PhotoPath";
                ALTER TABLE "Item" DROP COLUMN "OriginalLanguage";
                ALTER TABLE "User" ADD COLUMN "LocaleRequired" TEXT NOT NULL DEFAULT 'en';
                UPDATE "User" SET "LocaleRequired" = "Locale";
                ALTER TABLE "User" DROP COLUMN "Locale";
                ALTER TABLE "User" RENAME COLUMN "LocaleRequired" TO "Locale";
                """);

            migrationBuilder.UpdateData(
                table: "User",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-00000000de1e"),
                column: "Locale",
                value: "en");
        }
    }
}
