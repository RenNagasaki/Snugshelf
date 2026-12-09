using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddArrLibraryEntries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ArrLibraryEntry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    EntryId = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    TmdbId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    TvdbId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    QualityProfileId = table.Column<int>(type: "integer", nullable: false),
                    HeldSeasons = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    SyncedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ArrLibraryEntry");
        }
    }
}
