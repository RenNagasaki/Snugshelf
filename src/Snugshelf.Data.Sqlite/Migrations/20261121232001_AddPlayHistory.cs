using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddPlayHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Item_LibraryId_Kind_SortTitle",
                table: "Item");

            migrationBuilder.AddColumn<string>(
                name: "SearchText",
                table: "Item",
                type: "TEXT",
                maxLength: 3000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SortKey",
                table: "Item",
                type: "TEXT",
                maxLength: 1000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "PlayEvent",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PlayedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    DurationTicks = table.Column<long>(type: "INTEGER", nullable: true),
                    Origin = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlayEvent", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PlayEvent_Item_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Item",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PlayEvent_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "UserItemState",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    PositionTicks = table.Column<long>(type: "INTEGER", nullable: false),
                    PlayCount = table.Column<int>(type: "INTEGER", nullable: false),
                    LastPlayedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    LastResumedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    Watched = table.Column<bool>(type: "INTEGER", nullable: false),
                    WatchedChangedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    Rating = table.Column<int>(type: "INTEGER", nullable: true),
                    Favorite = table.Column<bool>(type: "INTEGER", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserItemState", x => new { x.UserId, x.ItemId });
                    table.ForeignKey(
                        name: "FK_UserItemState_Item_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Item",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UserItemState_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Item_LibraryId_Kind_AddedAt",
                table: "Item",
                columns: new[] { "LibraryId", "Kind", "AddedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Item_LibraryId_Kind_SortKey_Id",
                table: "Item",
                columns: new[] { "LibraryId", "Kind", "SortKey", "Id" });

            migrationBuilder.CreateIndex(
                name: "IX_PlayEvent_ItemId_PlayedAt",
                table: "PlayEvent",
                columns: new[] { "ItemId", "PlayedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PlayEvent_UserId_ItemId_PlayedAt",
                table: "PlayEvent",
                columns: new[] { "UserId", "ItemId", "PlayedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_UserItemState_ItemId_Watched",
                table: "UserItemState",
                columns: new[] { "ItemId", "Watched" });

            migrationBuilder.CreateIndex(
                name: "IX_UserItemState_UserId_LastPlayedAt",
                table: "UserItemState",
                columns: new[] { "UserId", "LastPlayedAt" });

            // Suchindex (M2 Welle 0a, Review 2026-11-21-m2-plans B-5): FTS5 ohne content=, weil die rowids von Item
            // (GUID-Schlüssel, implizite rowid) nach VACUUM/VACUUM INTO nicht stabil sind. Die Zuordnung rowid → ItemId
            // hält ItemSearchKey mit INTEGER PRIMARY KEY (stabil). Gepflegt nur per Trigger, kein Modul schreibt.
            migrationBuilder.Sql("CREATE TABLE ItemSearchKey (Rowid INTEGER PRIMARY KEY, ItemId TEXT NOT NULL UNIQUE)");
            migrationBuilder.Sql("CREATE VIRTUAL TABLE ItemSearch USING fts5(SearchText, tokenize = 'unicode61 remove_diacritics 2')");
            migrationBuilder.Sql("INSERT INTO ItemSearchKey (ItemId) SELECT Id FROM Item");
            migrationBuilder.Sql("INSERT INTO ItemSearch (rowid, SearchText) SELECT k.Rowid, i.SearchText FROM Item i JOIN ItemSearchKey k ON k.ItemId = i.Id");
            migrationBuilder.Sql("""
                CREATE TRIGGER Item_Search_Insert AFTER INSERT ON Item BEGIN
                    INSERT INTO ItemSearchKey (ItemId) VALUES (NEW.Id);
                    INSERT INTO ItemSearch (rowid, SearchText) VALUES ((SELECT Rowid FROM ItemSearchKey WHERE ItemId = NEW.Id), NEW.SearchText);
                END
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER Item_Search_Update AFTER UPDATE OF SearchText ON Item BEGIN
                    UPDATE ItemSearch SET SearchText = NEW.SearchText WHERE rowid = (SELECT Rowid FROM ItemSearchKey WHERE ItemId = NEW.Id);
                END
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER Item_Search_Delete AFTER DELETE ON Item BEGIN
                    DELETE FROM ItemSearch WHERE rowid = (SELECT Rowid FROM ItemSearchKey WHERE ItemId = OLD.Id);
                    DELETE FROM ItemSearchKey WHERE ItemId = OLD.Id;
                END
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS Item_Search_Delete");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS Item_Search_Update");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS Item_Search_Insert");
            migrationBuilder.Sql("DROP TABLE IF EXISTS ItemSearch");
            migrationBuilder.Sql("DROP TABLE IF EXISTS ItemSearchKey");

            migrationBuilder.DropTable(
                name: "PlayEvent");

            migrationBuilder.DropTable(
                name: "UserItemState");

            migrationBuilder.DropIndex(
                name: "IX_Item_LibraryId_Kind_AddedAt",
                table: "Item");

            migrationBuilder.DropIndex(
                name: "IX_Item_LibraryId_Kind_SortKey_Id",
                table: "Item");

            migrationBuilder.DropColumn(
                name: "SearchText",
                table: "Item");

            migrationBuilder.DropColumn(
                name: "SortKey",
                table: "Item");

            migrationBuilder.CreateIndex(
                name: "IX_Item_LibraryId_Kind_SortTitle",
                table: "Item",
                columns: new[] { "LibraryId", "Kind", "SortTitle" });
        }
    }
}
