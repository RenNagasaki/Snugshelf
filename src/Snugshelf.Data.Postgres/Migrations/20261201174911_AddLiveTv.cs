using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddLiveTv : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_PlaybackSession_OpenPerDevice",
                table: "PlaybackSession");

            migrationBuilder.AddColumn<bool>(
                name: "CanCreateChannels",
                table: "User",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "LiveTvCreators",
                table: "ServerSettings",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "LiveTvDefaultPlayback",
                table: "ServerSettings",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<Guid>(
                name: "ChannelId",
                table: "PlaybackSession",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Role",
                table: "PlaybackSession",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Normal");

            migrationBuilder.AddColumn<Guid>(
                name: "ViewerId",
                table: "PlaybackSession",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ChaptersProbedAt",
                table: "MediaFile",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Channel",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Visibility = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Playback = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Seed = table.Column<long>(type: "bigint", nullable: false),
                    Epoch = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    TimeZone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    RoundStartMinutes = table.Column<int>(type: "integer", nullable: true),
                    ProfileKey = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    LowProfileKey = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    AudioLanguage = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    SubtitleRule = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    SubtitleLanguage = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                    LogoHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    LogoPosition = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    LogoMode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    AgeRating = table.Column<int>(type: "integer", nullable: true),
                    HasUnrated = table.Column<bool>(type: "boolean", nullable: false),
                    RatingStale = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ScheduleVersion = table.Column<long>(type: "bigint", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Channel", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Channel_User_OwnerUserId",
                        column: x => x.OwnerUserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ClipTag",
                columns: table => new
                {
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Tag = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Source = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClipTag", x => new { x.ItemId, x.Tag });
                    table.ForeignKey(
                        name: "FK_ClipTag_Item_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Item",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "FillerPreset",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OwnerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Condition = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    MidRollMode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    IntervalMinutes = table.Column<int>(type: "integer", nullable: true),
                    MinSpacingMinutes = table.Column<int>(type: "integer", nullable: false),
                    ClipCount = table.Column<int>(type: "integer", nullable: false),
                    Order = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ClipLibraryId = table.Column<Guid>(type: "uuid", nullable: true),
                    ClipTag = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FillerPreset", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FillerPreset_Library_ClipLibraryId",
                        column: x => x.ClipLibraryId,
                        principalTable: "Library",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_FillerPreset_User_OwnerUserId",
                        column: x => x.OwnerUserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "MediaChapter",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    MediaFileId = table.Column<Guid>(type: "uuid", nullable: false),
                    Index = table.Column<int>(type: "integer", nullable: false),
                    StartTicks = table.Column<long>(type: "bigint", nullable: false),
                    EndTicks = table.Column<long>(type: "bigint", nullable: false),
                    Title = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaChapter", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaChapter_MediaFile_MediaFileId",
                        column: x => x.MediaFileId,
                        principalTable: "MediaFile",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ChannelLibrary",
                columns: table => new
                {
                    ChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    LibraryId = table.Column<Guid>(type: "uuid", nullable: false),
                    IsClipLibrary = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChannelLibrary", x => new { x.ChannelId, x.LibraryId });
                    table.ForeignKey(
                        name: "FK_ChannelLibrary_Channel_ChannelId",
                        column: x => x.ChannelId,
                        principalTable: "Channel",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ChannelLibrary_Library_LibraryId",
                        column: x => x.LibraryId,
                        principalTable: "Library",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ChannelMember",
                columns: table => new
                {
                    ChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChannelMember", x => new { x.ChannelId, x.UserId });
                    table.ForeignKey(
                        name: "FK_ChannelMember_Channel_ChannelId",
                        column: x => x.ChannelId,
                        principalTable: "Channel",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ChannelMember_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ScheduleBlock",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    Index = table.Column<int>(type: "integer", nullable: false),
                    Days = table.Column<int>(type: "integer", nullable: false),
                    StartLocal = table.Column<TimeOnly>(type: "time without time zone", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleBlock", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScheduleBlock_Channel_ChannelId",
                        column: x => x.ChannelId,
                        principalTable: "Channel",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ChannelFiller",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    Role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    FillerPresetId = table.Column<Guid>(type: "uuid", nullable: false),
                    BlockId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChannelFiller", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ChannelFiller_Channel_ChannelId",
                        column: x => x.ChannelId,
                        principalTable: "Channel",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ChannelFiller_FillerPreset_FillerPresetId",
                        column: x => x.FillerPresetId,
                        principalTable: "FillerPreset",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ChannelFiller_ScheduleBlock_BlockId",
                        column: x => x.BlockId,
                        principalTable: "ScheduleBlock",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ScheduleEntry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BlockId = table.Column<Guid>(type: "uuid", nullable: false),
                    Index = table.Column<int>(type: "integer", nullable: false),
                    SourceKind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    SourceItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    SourcePlaylistId = table.Column<Guid>(type: "uuid", nullable: true),
                    Order = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    PlayMode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Count = table.Column<int>(type: "integer", nullable: true),
                    DurationMinutes = table.Column<int>(type: "integer", nullable: true),
                    FixedStartLocal = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    MinRepeatDistance = table.Column<int>(type: "integer", nullable: true),
                    CustomTitle = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    KeepMultiPartTogether = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ScheduleEntry", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ScheduleEntry_Item_SourceItemId",
                        column: x => x.SourceItemId,
                        principalTable: "Item",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ScheduleEntry_Playlist_SourcePlaylistId",
                        column: x => x.SourcePlaylistId,
                        principalTable: "Playlist",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ScheduleEntry_ScheduleBlock_BlockId",
                        column: x => x.BlockId,
                        principalTable: "ScheduleBlock",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ChannelProgram",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ChannelId = table.Column<Guid>(type: "uuid", nullable: false),
                    StartsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    EndsAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    MediaVersionId = table.Column<Guid>(type: "uuid", nullable: true),
                    InPointTicks = table.Column<long>(type: "bigint", nullable: false),
                    OutPointTicks = table.Column<long>(type: "bigint", nullable: false),
                    Role = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    EntryId = table.Column<Guid>(type: "uuid", nullable: true),
                    GroupId = table.Column<long>(type: "bigint", nullable: false),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ChannelProgram", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ChannelProgram_Channel_ChannelId",
                        column: x => x.ChannelId,
                        principalTable: "Channel",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ChannelProgram_Item_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Item",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ChannelProgram_MediaVersion_MediaVersionId",
                        column: x => x.MediaVersionId,
                        principalTable: "MediaVersion",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ChannelProgram_ScheduleEntry_EntryId",
                        column: x => x.EntryId,
                        principalTable: "ScheduleEntry",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "SourcePosition",
                columns: table => new
                {
                    EntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Round = table.Column<int>(type: "integer", nullable: false),
                    Index = table.Column<int>(type: "integer", nullable: false),
                    RoundSeed = table.Column<long>(type: "bigint", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SourcePosition", x => x.EntryId);
                    table.ForeignKey(
                        name: "FK_SourcePosition_ScheduleEntry_EntryId",
                        column: x => x.EntryId,
                        principalTable: "ScheduleEntry",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "ServerSettings",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-000000000002"),
                columns: new[] { "LiveTvCreators", "LiveTvDefaultPlayback" },
                values: new object[] { "Admins", "ClientStitching" });

            migrationBuilder.UpdateData(
                table: "User",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-00000000de1e"),
                column: "CanCreateChannels",
                value: false);

            migrationBuilder.CreateIndex(
                name: "IX_PlaybackSession_ChannelId",
                table: "PlaybackSession",
                column: "ChannelId");

            migrationBuilder.CreateIndex(
                name: "IX_PlaybackSession_OpenPerDevice",
                table: "PlaybackSession",
                column: "DeviceId",
                unique: true,
                filter: "\"EndedAt\" IS NULL AND \"Role\" <> 'Preloaded'");

            migrationBuilder.CreateIndex(
                name: "IX_PlaybackSession_PreloadPerDevice",
                table: "PlaybackSession",
                column: "DeviceId",
                unique: true,
                filter: "\"EndedAt\" IS NULL AND \"Role\" = 'Preloaded'");

            migrationBuilder.CreateIndex(
                name: "IX_PlaybackSession_ViewerId",
                table: "PlaybackSession",
                column: "ViewerId");

            migrationBuilder.CreateIndex(
                name: "IX_Channel_Number",
                table: "Channel",
                column: "Number",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Channel_OwnerUserId",
                table: "Channel",
                column: "OwnerUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ChannelFiller_BlockId",
                table: "ChannelFiller",
                column: "BlockId");

            migrationBuilder.CreateIndex(
                name: "IX_ChannelFiller_ChannelWide",
                table: "ChannelFiller",
                columns: new[] { "ChannelId", "Role" },
                unique: true,
                filter: "\"BlockId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ChannelFiller_FillerPresetId",
                table: "ChannelFiller",
                column: "FillerPresetId");

            migrationBuilder.CreateIndex(
                name: "IX_ChannelFiller_PerBlock",
                table: "ChannelFiller",
                columns: new[] { "ChannelId", "Role", "BlockId" },
                unique: true,
                filter: "\"BlockId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_ChannelLibrary_LibraryId",
                table: "ChannelLibrary",
                column: "LibraryId");

            migrationBuilder.CreateIndex(
                name: "IX_ChannelMember_UserId",
                table: "ChannelMember",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_ChannelProgram_ChannelId_EndsAt",
                table: "ChannelProgram",
                columns: new[] { "ChannelId", "EndsAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ChannelProgram_ChannelId_StartsAt",
                table: "ChannelProgram",
                columns: new[] { "ChannelId", "StartsAt" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ChannelProgram_EntryId",
                table: "ChannelProgram",
                column: "EntryId");

            migrationBuilder.CreateIndex(
                name: "IX_ChannelProgram_ItemId",
                table: "ChannelProgram",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_ChannelProgram_MediaVersionId",
                table: "ChannelProgram",
                column: "MediaVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_ClipTag_Tag",
                table: "ClipTag",
                column: "Tag");

            migrationBuilder.CreateIndex(
                name: "IX_FillerPreset_ClipLibraryId",
                table: "FillerPreset",
                column: "ClipLibraryId");

            migrationBuilder.CreateIndex(
                name: "IX_FillerPreset_OwnerUserId",
                table: "FillerPreset",
                column: "OwnerUserId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaChapter_MediaFileId_Index",
                table: "MediaChapter",
                columns: new[] { "MediaFileId", "Index" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleBlock_ChannelId_Index",
                table: "ScheduleBlock",
                columns: new[] { "ChannelId", "Index" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleEntry_BlockId_Index",
                table: "ScheduleEntry",
                columns: new[] { "BlockId", "Index" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleEntry_SourceItemId",
                table: "ScheduleEntry",
                column: "SourceItemId");

            migrationBuilder.CreateIndex(
                name: "IX_ScheduleEntry_SourcePlaylistId",
                table: "ScheduleEntry",
                column: "SourcePlaylistId");

            migrationBuilder.AddForeignKey(
                name: "FK_PlaybackSession_Channel_ChannelId",
                table: "PlaybackSession",
                column: "ChannelId",
                principalTable: "Channel",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PlaybackSession_Channel_ChannelId",
                table: "PlaybackSession");

            migrationBuilder.DropTable(
                name: "ChannelFiller");

            migrationBuilder.DropTable(
                name: "ChannelLibrary");

            migrationBuilder.DropTable(
                name: "ChannelMember");

            migrationBuilder.DropTable(
                name: "ChannelProgram");

            migrationBuilder.DropTable(
                name: "ClipTag");

            migrationBuilder.DropTable(
                name: "MediaChapter");

            migrationBuilder.DropTable(
                name: "SourcePosition");

            migrationBuilder.DropTable(
                name: "FillerPreset");

            migrationBuilder.DropTable(
                name: "ScheduleEntry");

            migrationBuilder.DropTable(
                name: "ScheduleBlock");

            migrationBuilder.DropTable(
                name: "Channel");

            migrationBuilder.DropIndex(
                name: "IX_PlaybackSession_ChannelId",
                table: "PlaybackSession");

            migrationBuilder.DropIndex(
                name: "IX_PlaybackSession_OpenPerDevice",
                table: "PlaybackSession");

            migrationBuilder.DropIndex(
                name: "IX_PlaybackSession_PreloadPerDevice",
                table: "PlaybackSession");

            migrationBuilder.DropIndex(
                name: "IX_PlaybackSession_ViewerId",
                table: "PlaybackSession");

            migrationBuilder.DropColumn(
                name: "CanCreateChannels",
                table: "User");

            migrationBuilder.DropColumn(
                name: "LiveTvCreators",
                table: "ServerSettings");

            migrationBuilder.DropColumn(
                name: "LiveTvDefaultPlayback",
                table: "ServerSettings");

            migrationBuilder.DropColumn(
                name: "ChannelId",
                table: "PlaybackSession");

            migrationBuilder.DropColumn(
                name: "Role",
                table: "PlaybackSession");

            migrationBuilder.DropColumn(
                name: "ViewerId",
                table: "PlaybackSession");

            migrationBuilder.DropColumn(
                name: "ChaptersProbedAt",
                table: "MediaFile");

            migrationBuilder.CreateIndex(
                name: "IX_PlaybackSession_OpenPerDevice",
                table: "PlaybackSession",
                column: "DeviceId",
                unique: true,
                filter: "\"EndedAt\" IS NULL");
        }
    }
}
