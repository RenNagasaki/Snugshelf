using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddAppearance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Appearance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Accent = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Mode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Corners = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Headings = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ServerName = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    HomeHero = table.Column<bool>(type: "boolean", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Appearance", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "Appearance",
                columns: new[] { "Id", "Accent", "Corners", "Headings", "HomeHero", "Mode", "ServerName", "UpdatedAt", "Version" },
                values: new object[] { new Guid("00000000-0000-7000-8000-000000000001"), "lilac", "round", "expressive", true, "dark", null, null, 0L });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Appearance");
        }
    }
}
