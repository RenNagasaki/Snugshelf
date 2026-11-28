using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddTrickplay : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TrickplayAt",
                table: "MediaVersion",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TrickplayCount",
                table: "MediaVersion",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TrickplaySource",
                table: "MediaVersion",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TrickplayAt",
                table: "MediaVersion");

            migrationBuilder.DropColumn(
                name: "TrickplayCount",
                table: "MediaVersion");

            migrationBuilder.DropColumn(
                name: "TrickplaySource",
                table: "MediaVersion");
        }
    }
}
