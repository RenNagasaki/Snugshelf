using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddCastPhotosAndThemes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ThemeMusicMuted",
                table: "User",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "BackdropEnabled",
                table: "ServerSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "FeaturedLibraryIds",
                table: "ServerSettings",
                type: "TEXT",
                maxLength: 8000,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "ThemeDownload",
                table: "ServerSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "ThemeMusicEnabled",
                table: "ServerSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "ThemeVolume",
                table: "ServerSettings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ProfilePath",
                table: "Person",
                type: "TEXT",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SearchKey",
                table: "Person",
                type: "TEXT",
                maxLength: 300,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "ThemePath",
                table: "Item",
                type: "TEXT",
                maxLength: 2048,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ThemeSize",
                table: "Item",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ThemeSource",
                table: "Item",
                type: "TEXT",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ThemeUpdatedAt",
                table: "Item",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.UpdateData(
                table: "ServerSettings",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-000000000002"),
                columns: new[] { "BackdropEnabled", "FeaturedLibraryIds", "ThemeDownload", "ThemeMusicEnabled", "ThemeVolume" },
                values: new object[] { true, "", false, true, 50 });

            migrationBuilder.UpdateData(
                table: "User",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-00000000de1e"),
                column: "ThemeMusicMuted",
                value: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ThemeMusicMuted",
                table: "User");

            migrationBuilder.DropColumn(
                name: "BackdropEnabled",
                table: "ServerSettings");

            migrationBuilder.DropColumn(
                name: "FeaturedLibraryIds",
                table: "ServerSettings");

            migrationBuilder.DropColumn(
                name: "ThemeDownload",
                table: "ServerSettings");

            migrationBuilder.DropColumn(
                name: "ThemeMusicEnabled",
                table: "ServerSettings");

            migrationBuilder.DropColumn(
                name: "ThemeVolume",
                table: "ServerSettings");

            migrationBuilder.DropColumn(
                name: "ProfilePath",
                table: "Person");

            migrationBuilder.DropColumn(
                name: "SearchKey",
                table: "Person");

            migrationBuilder.DropColumn(
                name: "ThemePath",
                table: "Item");

            migrationBuilder.DropColumn(
                name: "ThemeSize",
                table: "Item");

            migrationBuilder.DropColumn(
                name: "ThemeSource",
                table: "Item");

            migrationBuilder.DropColumn(
                name: "ThemeUpdatedAt",
                table: "Item");
        }
    }
}
