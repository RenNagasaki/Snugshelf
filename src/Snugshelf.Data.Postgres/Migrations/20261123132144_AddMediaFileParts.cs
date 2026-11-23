using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddMediaFileParts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PartNumber",
                table: "MediaFile",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<TimeSpan>(
                name: "Runtime",
                table: "MediaFile",
                type: "interval",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_MediaFile_MediaVersionId_PartNumber",
                table: "MediaFile",
                columns: new[] { "MediaVersionId", "PartNumber" },
                unique: true,
                filter: "\"PartNumber\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_MediaFile_MediaVersionId_PartNumber",
                table: "MediaFile");

            migrationBuilder.DropColumn(
                name: "PartNumber",
                table: "MediaFile");

            migrationBuilder.DropColumn(
                name: "Runtime",
                table: "MediaFile");
        }
    }
}
