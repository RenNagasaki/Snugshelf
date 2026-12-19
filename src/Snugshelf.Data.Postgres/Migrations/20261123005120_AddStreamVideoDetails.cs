using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddStreamVideoDetails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "BitDepth",
                table: "MediaStream",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Level",
                table: "MediaStream",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Profile",
                table: "MediaStream",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BitDepth",
                table: "MediaStream");

            migrationBuilder.DropColumn(
                name: "Level",
                table: "MediaStream");

            migrationBuilder.DropColumn(
                name: "Profile",
                table: "MediaStream");
        }
    }
}
