using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddPersonDetailsAndWishes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Biography",
                table: "Person",
                type: "character varying(20000)",
                maxLength: 20000,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "BirthDate",
                table: "Person",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BirthPlace",
                table: "Person",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "DeathDate",
                table: "Person",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DetailsFetchedAt",
                table: "Person",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DetailsLanguage",
                table: "Person",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "KnownFor",
                table: "Person",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "WatchlistWish",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    TmdbId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Year = table.Column<int>(type: "integer", nullable: true),
                    PosterPath = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    AddedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WatchlistWish", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WatchlistWish_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WatchlistWish_Kind_TmdbId",
                table: "WatchlistWish",
                columns: new[] { "Kind", "TmdbId" });

            migrationBuilder.CreateIndex(
                name: "IX_WatchlistWish_UserId_Kind_TmdbId",
                table: "WatchlistWish",
                columns: new[] { "UserId", "Kind", "TmdbId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WatchlistWish");

            migrationBuilder.DropColumn(
                name: "Biography",
                table: "Person");

            migrationBuilder.DropColumn(
                name: "BirthDate",
                table: "Person");

            migrationBuilder.DropColumn(
                name: "BirthPlace",
                table: "Person");

            migrationBuilder.DropColumn(
                name: "DeathDate",
                table: "Person");

            migrationBuilder.DropColumn(
                name: "DetailsFetchedAt",
                table: "Person");

            migrationBuilder.DropColumn(
                name: "DetailsLanguage",
                table: "Person");

            migrationBuilder.DropColumn(
                name: "KnownFor",
                table: "Person");
        }
    }
}
