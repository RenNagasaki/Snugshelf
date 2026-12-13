using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddAppSyncTimestamps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Column, backfill, then NOT NULL: no column default, so only new code inserts rows (D50, D157).
            migrationBuilder.AddColumn<long>(
                name: "UpdatedAt",
                table: "UserItemState",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "AccessChangedAt",
                table: "User",
                type: "INTEGER",
                nullable: true);

            // UTC ticks like UtcTicksConverter, cut to microseconds. max() is NULL when any argument is NULL, so every
            // argument is a COALESCE chain over all four columns.
            migrationBuilder.Sql("""
                UPDATE "UserItemState" SET "UpdatedAt" = COALESCE(
                    max(COALESCE("LastPlayedAt", "WatchedChangedAt", "WatchlistAddedAt", "LastResumedAt"),
                        COALESCE("WatchedChangedAt", "WatchlistAddedAt", "LastResumedAt", "LastPlayedAt"),
                        COALESCE("WatchlistAddedAt", "LastResumedAt", "LastPlayedAt", "WatchedChangedAt"),
                        COALESCE("LastResumedAt", "LastPlayedAt", "WatchedChangedAt", "WatchlistAddedAt")),
                    CAST((julianday('now') - 1721425.5) * 86400000000 AS INTEGER) * 10);
                UPDATE "User" SET "AccessChangedAt" = CAST((julianday('now') - 1721425.5) * 86400000000 AS INTEGER) * 10;
                """);

            migrationBuilder.UpdateData(
                table: "User",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-00000000de1e"),
                column: "AccessChangedAt",
                value: 639306432000000000L);

            migrationBuilder.AlterColumn<long>(
                name: "UpdatedAt",
                table: "UserItemState",
                type: "INTEGER",
                nullable: false,
                oldClrType: typeof(long),
                oldType: "INTEGER",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "AccessChangedAt",
                table: "User",
                type: "INTEGER",
                nullable: false,
                oldClrType: typeof(long),
                oldType: "INTEGER",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_UserItemState_UserId_UpdatedAt",
                table: "UserItemState",
                columns: new[] { "UserId", "UpdatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_UserItemState_UserId_UpdatedAt",
                table: "UserItemState");

            migrationBuilder.DropColumn(
                name: "UpdatedAt",
                table: "UserItemState");

            migrationBuilder.DropColumn(
                name: "AccessChangedAt",
                table: "User");
        }
    }
}
