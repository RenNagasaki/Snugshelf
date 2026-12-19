using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddAppSyncTimestamps : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Column, backfill, then NOT NULL: no column default, so only new code inserts rows (D50, D157).
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "UpdatedAt",
                table: "UserItemState",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AccessChangedAt",
                table: "User",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE "UserItemState" SET "UpdatedAt" = COALESCE(
                    GREATEST("LastPlayedAt", "WatchedChangedAt", "WatchlistAddedAt", "LastResumedAt"),
                    date_trunc('microseconds', now()));
                UPDATE "User" SET "AccessChangedAt" = date_trunc('microseconds', now());
                """);

            migrationBuilder.UpdateData(
                table: "User",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-00000000de1e"),
                column: "AccessChangedAt",
                value: new DateTimeOffset(new DateTime(2026, 11, 19, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "UpdatedAt",
                table: "UserItemState",
                type: "timestamp with time zone",
                nullable: false,
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone",
                oldNullable: true);

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "AccessChangedAt",
                table: "User",
                type: "timestamp with time zone",
                nullable: false,
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone",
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
