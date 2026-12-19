using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddStreamDimensions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Height",
                table: "MediaStream",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Width",
                table: "MediaStream",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Height",
                table: "MediaStream");

            migrationBuilder.DropColumn(
                name: "Width",
                table: "MediaStream");
        }
    }
}
