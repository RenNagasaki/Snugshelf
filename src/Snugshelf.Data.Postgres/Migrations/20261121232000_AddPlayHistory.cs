using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NpgsqlTypes;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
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
                type: "character varying(3000)",
                maxLength: 3000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "SortKey",
                table: "Item",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: false,
                defaultValue: "",
                collation: "C");

            migrationBuilder.AddColumn<NpgsqlTsVector>(
                name: "SearchVector",
                table: "Item",
                type: "tsvector",
                nullable: true,
                computedColumnSql: "to_tsvector('simple', \"SearchText\")",
                stored: true);

            migrationBuilder.CreateTable(
                name: "PlayEvent",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    PlayedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DurationTicks = table.Column<long>(type: "bigint", nullable: true),
                    Origin = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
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
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    PositionTicks = table.Column<long>(type: "bigint", nullable: false),
                    PlayCount = table.Column<int>(type: "integer", nullable: false),
                    LastPlayedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastResumedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Watched = table.Column<bool>(type: "boolean", nullable: false),
                    WatchedChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Rating = table.Column<int>(type: "integer", nullable: true),
                    Favorite = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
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
                name: "IX_Item_SearchText",
                table: "Item",
                column: "SearchText")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_Item_SearchVector",
                table: "Item",
                column: "SearchVector")
                .Annotation("Npgsql:IndexMethod", "gin");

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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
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

            migrationBuilder.DropIndex(
                name: "IX_Item_SearchText",
                table: "Item");

            migrationBuilder.DropIndex(
                name: "IX_Item_SearchVector",
                table: "Item");

            migrationBuilder.DropColumn(
                name: "SearchVector",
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
