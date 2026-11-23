using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddStreamSampleRate : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ExternalStreamIndex",
                table: "MediaStream",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SampleRate",
                table: "MediaStream",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ExternalStreamIndex",
                table: "MediaStream");

            migrationBuilder.DropColumn(
                name: "SampleRate",
                table: "MediaStream");
        }
    }
}
