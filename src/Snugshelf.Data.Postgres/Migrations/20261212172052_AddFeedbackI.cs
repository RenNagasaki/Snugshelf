using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddFeedbackI : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Collection_TmdbId",
                table: "Collection");

            migrationBuilder.AddColumn<string>(
                name: "AvatarFile",
                table: "User",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NotificationPrefs",
                table: "User",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<DateOnly>(
                name: "EpisodeAirCheckedThrough",
                table: "ServerSettings",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PlexClientIdentifier",
                table: "ServerSettings",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "YouTubeApiKeyEncrypted",
                table: "ServerSettings",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "YouTubeOAuthClientId",
                table: "ServerSettings",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "YouTubeOAuthClientSecretEncrypted",
                table: "ServerSettings",
                type: "character varying(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImportKey",
                table: "Playlist",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AddedByUserId",
                table: "ItemCollection",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "Position",
                table: "ItemCollection",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ImportSourceId",
                table: "Invitation",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PresetAvatarFile",
                table: "Invitation",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PresetName",
                table: "Invitation",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceAccountKey",
                table: "Invitation",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CreatedAt",
                table: "Collection",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FilterJson",
                table: "Collection",
                type: "character varying(8000)",
                maxLength: 8000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "Collection",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Tmdb");

            migrationBuilder.AddColumn<Guid>(
                name: "LibraryId",
                table: "Collection",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "OwnerUserId",
                table: "Collection",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<double>(
                name: "LogoAspect",
                table: "Appearance",
                type: "double precision",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LogoFile",
                table: "Appearance",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ItemReview",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Text = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ItemReview", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ItemReview_Item_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Item",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ItemReview_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "Recommendation",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    FromUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    ToUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    TmdbId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    AgeRating = table.Column<int>(type: "integer", nullable: true),
                    FromShelf = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    DismissedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Recommendation", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Recommendation_User_FromUserId",
                        column: x => x.FromUserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Recommendation_User_ToUserId",
                        column: x => x.ToUserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UserNotification",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    DedupeKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TargetItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    TargetLibraryId = table.Column<Guid>(type: "uuid", nullable: true),
                    TargetKind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    TargetTmdbId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    TargetAgeRating = table.Column<int>(type: "integer", nullable: true),
                    PayloadJson = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReadAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserNotification", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UserNotification_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "YouTubeChannel",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChannelId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    ThumbUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    FeedETag = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    FeedLastModified = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    LastFetchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FailedRuns = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_YouTubeChannel", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "YouTubeVideoState",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    VideoId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    WatchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PositionSeconds = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_YouTubeVideoState", x => x.Id);
                    table.ForeignKey(
                        name: "FK_YouTubeVideoState_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "YouTubeFollow",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    LibraryId = table.Column<Guid>(type: "uuid", nullable: false),
                    YouTubeChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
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
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    VideoId = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    YouTubeChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    PublishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ThumbUrl = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    FetchedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Unavailable = table.Column<bool>(type: "boolean", nullable: false)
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
                table: "Appearance",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-000000000001"),
                columns: new[] { "LogoAspect", "LogoFile" },
                values: new object[] { null, null });

            migrationBuilder.UpdateData(
                table: "ServerSettings",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-000000000002"),
                columns: new[] { "EpisodeAirCheckedThrough", "PlexClientIdentifier", "YouTubeApiKeyEncrypted", "YouTubeOAuthClientId", "YouTubeOAuthClientSecretEncrypted" },
                values: new object[] { null, null, null, null, null });

            migrationBuilder.UpdateData(
                table: "User",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-00000000de1e"),
                columns: new[] { "AvatarFile", "NotificationPrefs" },
                values: new object[] { null, null });

            migrationBuilder.CreateIndex(
                name: "IX_Playlist_UserId_ImportKey",
                table: "Playlist",
                columns: new[] { "UserId", "ImportKey" },
                unique: true,
                filter: "\"ImportKey\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ItemCollection_AddedByUserId",
                table: "ItemCollection",
                column: "AddedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Invitation_ImportSourceId",
                table: "Invitation",
                column: "ImportSourceId");

            migrationBuilder.CreateIndex(
                name: "IX_Collection_LibraryId_OwnerUserId",
                table: "Collection",
                columns: new[] { "LibraryId", "OwnerUserId" });

            migrationBuilder.CreateIndex(
                name: "IX_Collection_OwnerUserId",
                table: "Collection",
                column: "OwnerUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Collection_TmdbId",
                table: "Collection",
                column: "TmdbId",
                unique: true,
                filter: "\"Kind\" = 'Tmdb'");

            migrationBuilder.CreateIndex(
                name: "IX_ItemReview_ItemId_CreatedAt",
                table: "ItemReview",
                columns: new[] { "ItemId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ItemReview_UserId_ItemId",
                table: "ItemReview",
                columns: new[] { "UserId", "ItemId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Recommendation_OpenPerTitle",
                table: "Recommendation",
                columns: new[] { "FromUserId", "ToUserId", "Kind", "TmdbId" },
                unique: true,
                filter: "\"DismissedAt\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Recommendation_ToUserId_DismissedAt",
                table: "Recommendation",
                columns: new[] { "ToUserId", "DismissedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_UserNotification_TargetItemId",
                table: "UserNotification",
                column: "TargetItemId");

            migrationBuilder.CreateIndex(
                name: "IX_UserNotification_TargetKind_TargetTmdbId",
                table: "UserNotification",
                columns: new[] { "TargetKind", "TargetTmdbId" });

            migrationBuilder.CreateIndex(
                name: "IX_UserNotification_TargetLibraryId",
                table: "UserNotification",
                column: "TargetLibraryId");

            migrationBuilder.CreateIndex(
                name: "IX_UserNotification_UserId_CreatedAt",
                table: "UserNotification",
                columns: new[] { "UserId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_UserNotification_UserId_Kind_DedupeKey",
                table: "UserNotification",
                columns: new[] { "UserId", "Kind", "DedupeKey" },
                unique: true);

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

            migrationBuilder.CreateIndex(
                name: "IX_YouTubeVideoState_UserId_VideoId",
                table: "YouTubeVideoState",
                columns: new[] { "UserId", "VideoId" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Collection_Library_LibraryId",
                table: "Collection",
                column: "LibraryId",
                principalTable: "Library",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Collection_User_OwnerUserId",
                table: "Collection",
                column: "OwnerUserId",
                principalTable: "User",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Invitation_ImportSource_ImportSourceId",
                table: "Invitation",
                column: "ImportSourceId",
                principalTable: "ImportSource",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "FK_ItemCollection_User_AddedByUserId",
                table: "ItemCollection",
                column: "AddedByUserId",
                principalTable: "User",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Collection_Library_LibraryId",
                table: "Collection");

            migrationBuilder.DropForeignKey(
                name: "FK_Collection_User_OwnerUserId",
                table: "Collection");

            migrationBuilder.DropForeignKey(
                name: "FK_Invitation_ImportSource_ImportSourceId",
                table: "Invitation");

            migrationBuilder.DropForeignKey(
                name: "FK_ItemCollection_User_AddedByUserId",
                table: "ItemCollection");

            migrationBuilder.DropTable(
                name: "ItemReview");

            migrationBuilder.DropTable(
                name: "Recommendation");

            migrationBuilder.DropTable(
                name: "UserNotification");

            migrationBuilder.DropTable(
                name: "YouTubeFollow");

            migrationBuilder.DropTable(
                name: "YouTubeVideo");

            migrationBuilder.DropTable(
                name: "YouTubeVideoState");

            migrationBuilder.DropTable(
                name: "YouTubeChannel");

            migrationBuilder.DropIndex(
                name: "IX_Playlist_UserId_ImportKey",
                table: "Playlist");

            migrationBuilder.DropIndex(
                name: "IX_ItemCollection_AddedByUserId",
                table: "ItemCollection");

            migrationBuilder.DropIndex(
                name: "IX_Invitation_ImportSourceId",
                table: "Invitation");

            migrationBuilder.DropIndex(
                name: "IX_Collection_LibraryId_OwnerUserId",
                table: "Collection");

            migrationBuilder.DropIndex(
                name: "IX_Collection_OwnerUserId",
                table: "Collection");

            migrationBuilder.DropIndex(
                name: "IX_Collection_TmdbId",
                table: "Collection");

            migrationBuilder.DropColumn(
                name: "AvatarFile",
                table: "User");

            migrationBuilder.DropColumn(
                name: "NotificationPrefs",
                table: "User");

            migrationBuilder.DropColumn(
                name: "EpisodeAirCheckedThrough",
                table: "ServerSettings");

            migrationBuilder.DropColumn(
                name: "PlexClientIdentifier",
                table: "ServerSettings");

            migrationBuilder.DropColumn(
                name: "YouTubeApiKeyEncrypted",
                table: "ServerSettings");

            migrationBuilder.DropColumn(
                name: "YouTubeOAuthClientId",
                table: "ServerSettings");

            migrationBuilder.DropColumn(
                name: "YouTubeOAuthClientSecretEncrypted",
                table: "ServerSettings");

            migrationBuilder.DropColumn(
                name: "ImportKey",
                table: "Playlist");

            migrationBuilder.DropColumn(
                name: "AddedByUserId",
                table: "ItemCollection");

            migrationBuilder.DropColumn(
                name: "Position",
                table: "ItemCollection");

            migrationBuilder.DropColumn(
                name: "ImportSourceId",
                table: "Invitation");

            migrationBuilder.DropColumn(
                name: "PresetAvatarFile",
                table: "Invitation");

            migrationBuilder.DropColumn(
                name: "PresetName",
                table: "Invitation");

            migrationBuilder.DropColumn(
                name: "SourceAccountKey",
                table: "Invitation");

            migrationBuilder.DropColumn(
                name: "CreatedAt",
                table: "Collection");

            migrationBuilder.DropColumn(
                name: "FilterJson",
                table: "Collection");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "Collection");

            migrationBuilder.DropColumn(
                name: "LibraryId",
                table: "Collection");

            migrationBuilder.DropColumn(
                name: "OwnerUserId",
                table: "Collection");

            migrationBuilder.DropColumn(
                name: "LogoAspect",
                table: "Appearance");

            migrationBuilder.DropColumn(
                name: "LogoFile",
                table: "Appearance");

            migrationBuilder.CreateIndex(
                name: "IX_Collection_TmdbId",
                table: "Collection",
                column: "TmdbId",
                unique: true);
        }
    }
}
