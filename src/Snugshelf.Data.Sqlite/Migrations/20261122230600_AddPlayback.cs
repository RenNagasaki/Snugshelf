using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddPlayback : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "MaxRemoteBitrate",
                table: "User",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxStreams",
                table: "User",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxTranscodes",
                table: "User",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PlaybackPrefs",
                table: "User",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "PlaybackSession",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    DeviceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ItemId = table.Column<Guid>(type: "TEXT", nullable: false),
                    MediaVersionId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Mode = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Decision = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: true),
                    IsRemote = table.Column<bool>(type: "INTEGER", nullable: false),
                    PositionTicks = table.Column<long>(type: "INTEGER", nullable: false),
                    StartedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    LastStreamedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    PausedSince = table.Column<long>(type: "INTEGER", nullable: true),
                    EndedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    EndReason = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PlaybackSession", x => x.Id);
                    table.ForeignKey(
                        name: "FK_PlaybackSession_Device_DeviceId",
                        column: x => x.DeviceId,
                        principalTable: "Device",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PlaybackSession_Item_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Item",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PlaybackSession_MediaVersion_MediaVersionId",
                        column: x => x.MediaVersionId,
                        principalTable: "MediaVersion",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_PlaybackSession_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "UserShowPrefs",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ShowId = table.Column<Guid>(type: "TEXT", nullable: false),
                    AudioLang = table.Column<string>(type: "TEXT", maxLength: 8, nullable: true),
                    SubtitleMode = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserShowPrefs", x => new { x.UserId, x.ShowId });
                    table.ForeignKey(
                        name: "FK_UserShowPrefs_Item_ShowId",
                        column: x => x.ShowId,
                        principalTable: "Item",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_UserShowPrefs_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.UpdateData(
                table: "User",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-00000000de1e"),
                columns: new[] { "MaxRemoteBitrate", "MaxStreams", "MaxTranscodes", "PlaybackPrefs" },
                values: new object[] { null, null, null, null });

            // D80, Review H-3: AddColumn + AddForeignKey baute PlayEvent unter SQLite außerhalb der Transaktion neu.
            // SQLite erlaubt ADD COLUMN mit REFERENCES bei Default NULL, der Snapshot kennt den FK trotzdem.
            migrationBuilder.Sql(
                "ALTER TABLE \"PlayEvent\" ADD COLUMN \"PlaybackSessionId\" TEXT NULL " +
                "CONSTRAINT \"FK_PlayEvent_PlaybackSession_PlaybackSessionId\" REFERENCES \"PlaybackSession\" (\"Id\") ON DELETE SET NULL;");

            migrationBuilder.CreateIndex(
                name: "IX_PlayEvent_PerSession",
                table: "PlayEvent",
                column: "PlaybackSessionId",
                unique: true,
                filter: "\"PlaybackSessionId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PlaybackSession_EndedAt_LastStreamedAt",
                table: "PlaybackSession",
                columns: new[] { "EndedAt", "LastStreamedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_PlaybackSession_ItemId",
                table: "PlaybackSession",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_PlaybackSession_MediaVersionId",
                table: "PlaybackSession",
                column: "MediaVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_PlaybackSession_OpenPerDevice",
                table: "PlaybackSession",
                column: "DeviceId",
                unique: true,
                filter: "\"EndedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PlaybackSession_UserId",
                table: "PlaybackSession",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_UserShowPrefs_ShowId",
                table: "UserShowPrefs",
                column: "ShowId");

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PlayEvent_PlaybackSession_PlaybackSessionId",
                table: "PlayEvent");

            migrationBuilder.DropTable(
                name: "PlaybackSession");

            migrationBuilder.DropTable(
                name: "UserShowPrefs");

            migrationBuilder.DropIndex(
                name: "IX_PlayEvent_PerSession",
                table: "PlayEvent");

            migrationBuilder.DropColumn(
                name: "MaxRemoteBitrate",
                table: "User");

            migrationBuilder.DropColumn(
                name: "MaxStreams",
                table: "User");

            migrationBuilder.DropColumn(
                name: "MaxTranscodes",
                table: "User");

            migrationBuilder.DropColumn(
                name: "PlaybackPrefs",
                table: "User");

            migrationBuilder.DropColumn(
                name: "PlaybackSessionId",
                table: "PlayEvent");
        }
    }
}
