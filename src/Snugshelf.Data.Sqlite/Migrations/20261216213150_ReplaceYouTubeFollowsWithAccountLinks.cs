using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class ReplaceYouTubeFollowsWithAccountLinks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DELETE FROM "UserNotification" WHERE "Kind" = 'youtube-video';
                """);

            migrationBuilder.DropTable(
                name: "YouTubeFollow");

            migrationBuilder.DropTable(
                name: "YouTubeVideo");

            migrationBuilder.DropTable(
                name: "YouTubeChannel");

            migrationBuilder.DropColumn(
                name: "YouTubeApiKeyEncrypted",
                table: "ServerSettings");

            migrationBuilder.AddColumn<long>(
                name: "UpdatedAt",
                table: "YouTubeVideoState",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.Sql("""
                UPDATE "YouTubeVideoState" SET "UpdatedAt" = CAST((julianday('now') - 1721425.5) * 86400000000 AS INTEGER) * 10;
                """);

            migrationBuilder.CreateTable(
                name: "YouTubeAccountLink",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    GoogleChannelId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    Title = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    TitleRefreshedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    RefreshTokenEncrypted = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    FeedBaselineAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ClientIdAtLink = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    State = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    RelinkReason = table.Column<string>(type: "TEXT", maxLength: 64, nullable: true),
                    LinkedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    NeedsRelinkSince = table.Column<long>(type: "INTEGER", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_YouTubeAccountLink", x => x.Id);
                    table.ForeignKey(
                        name: "FK_YouTubeAccountLink_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "YouTubeChannelMute",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    ChannelId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_YouTubeChannelMute", x => x.Id);
                    table.ForeignKey(
                        name: "FK_YouTubeChannelMute_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "YouTubeSeenVideo",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    VideoId = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    ChannelId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    SeenAt = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_YouTubeSeenVideo", x => x.Id);
                    table.ForeignKey(
                        name: "FK_YouTubeSeenVideo_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_YouTubeVideoState_UpdatedAt",
                table: "YouTubeVideoState",
                column: "UpdatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_YouTubeAccountLink_UserId",
                table: "YouTubeAccountLink",
                column: "UserId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_YouTubeChannelMute_UserId_ChannelId",
                table: "YouTubeChannelMute",
                columns: new[] { "UserId", "ChannelId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_YouTubeSeenVideo_SeenAt",
                table: "YouTubeSeenVideo",
                column: "SeenAt");

            migrationBuilder.CreateIndex(
                name: "IX_YouTubeSeenVideo_UserId_VideoId",
                table: "YouTubeSeenVideo",
                columns: new[] { "UserId", "VideoId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "YouTubeAccountLink");

            migrationBuilder.DropTable(
                name: "YouTubeChannelMute");

            migrationBuilder.DropTable(
                name: "YouTubeSeenVideo");

            migrationBuilder.DropIndex(
                name: "IX_YouTubeVideoState_UpdatedAt",
                table: "YouTubeVideoState");

            migrationBuilder.DropColumn(
                name: "UpdatedAt",
                table: "YouTubeVideoState");

            migrationBuilder.AddColumn<string>(
                name: "YouTubeApiKeyEncrypted",
                table: "ServerSettings",
                type: "TEXT",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "YouTubeChannel",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ChannelId = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    FailedRuns = table.Column<int>(type: "INTEGER", nullable: false),
                    FeedETag = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    FeedLastModified = table.Column<string>(type: "TEXT", maxLength: 300, nullable: true),
                    LastFetchedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    ThumbUrl = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    Title = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_YouTubeChannel", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "YouTubeFollow",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    LibraryId = table.Column<Guid>(type: "TEXT", nullable: false),
                    UserId = table.Column<Guid>(type: "TEXT", nullable: false),
                    YouTubeChannelId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_YouTubeFollow", x => x.Id);
                    table.ForeignKey(
                        name: "FK_YouTubeFollow_Library_LibraryId",
                        column: x => x.LibraryId,
                        principalTable: "Library",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_YouTubeFollow_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_YouTubeFollow_YouTubeChannel_YouTubeChannelId",
                        column: x => x.YouTubeChannelId,
                        principalTable: "YouTubeChannel",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "YouTubeVideo",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    FetchedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    PublishedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    ThumbUrl = table.Column<string>(type: "TEXT", maxLength: 1000, nullable: true),
                    Title = table.Column<string>(type: "TEXT", maxLength: 300, nullable: false),
                    Unavailable = table.Column<bool>(type: "INTEGER", nullable: false),
                    VideoId = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    YouTubeChannelId = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_YouTubeVideo", x => x.Id);
                    table.ForeignKey(
                        name: "FK_YouTubeVideo_YouTubeChannel_YouTubeChannelId",
                        column: x => x.YouTubeChannelId,
                        principalTable: "YouTubeChannel",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "ServerSettings",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-000000000002"),
                column: "YouTubeApiKeyEncrypted",
                value: null);

            migrationBuilder.CreateIndex(
                name: "IX_YouTubeChannel_ChannelId",
                table: "YouTubeChannel",
                column: "ChannelId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_YouTubeFollow_LibraryId",
                table: "YouTubeFollow",
                column: "LibraryId");

            migrationBuilder.CreateIndex(
                name: "IX_YouTubeFollow_UserId_LibraryId_YouTubeChannelId",
                table: "YouTubeFollow",
                columns: new[] { "UserId", "LibraryId", "YouTubeChannelId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_YouTubeFollow_YouTubeChannelId",
                table: "YouTubeFollow",
                column: "YouTubeChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_YouTubeVideo_FetchedAt",
                table: "YouTubeVideo",
                column: "FetchedAt");

            migrationBuilder.CreateIndex(
                name: "IX_YouTubeVideo_VideoId",
                table: "YouTubeVideo",
                column: "VideoId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_YouTubeVideo_YouTubeChannelId_PublishedAt",
                table: "YouTubeVideo",
                columns: new[] { "YouTubeChannelId", "PublishedAt" });
        }
    }
}
