using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddLibrariesItemsJobs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MaxAge",
                table: "User",
                type: "integer",
                nullable: true);

            // Bestehende User: Hide wie im Modell (der Standard von EF wäre "", das kein Enum-Wert ist).
            migrationBuilder.AddColumn<string>(
                name: "UnratedPolicy",
                table: "User",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "Hide");

            migrationBuilder.CreateTable(
                name: "ArrInstance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    BaseUrl = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    ApiKeyEncrypted = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    PathMappings = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    RemoveEntryAfterDelete = table.Column<bool>(type: "boolean", nullable: false),
                    WebhookSecretHash = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArrInstance", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Job",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    State = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    TargetType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    TargetId = table.Column<Guid>(type: "uuid", nullable: true),
                    Parameters = table.Column<string>(type: "character varying(100000)", maxLength: 100000, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Progress = table.Column<double>(type: "double precision", nullable: true),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Error = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Job", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Library",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    RatingCountry = table.Column<string>(type: "character varying(2)", maxLength: 2, nullable: false),
                    Settings = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    ScanSchedule = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    ArrInstanceId = table.Column<Guid>(type: "uuid", nullable: true),
                    HistoryBaselineAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DeletingAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Library", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Library_ArrInstance_ArrInstanceId",
                        column: x => x.ArrInstanceId,
                        principalTable: "ArrInstance",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "Item",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LibraryId = table.Column<Guid>(type: "uuid", nullable: false),
                    ParentId = table.Column<Guid>(type: "uuid", nullable: true),
                    Kind = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Title = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    SortTitle = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    OriginalTitle = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Year = table.Column<int>(type: "integer", nullable: true),
                    IndexNumber = table.Column<int>(type: "integer", nullable: true),
                    ParentIndexNumber = table.Column<int>(type: "integer", nullable: true),
                    AddedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AddedAtSource = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ReleaseDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Summary = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: true),
                    Rating = table.Column<int>(type: "integer", nullable: true),
                    ContentRating = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    AgeRating = table.Column<int>(type: "integer", nullable: true),
                    EffectiveAgeRating = table.Column<int>(type: "integer", nullable: true),
                    Runtime = table.Column<TimeSpan>(type: "interval", nullable: true),
                    LockedFields = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    ExtraJson = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false),
                    RemovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ReactivatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Item", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Item_Item_ParentId",
                        column: x => x.ParentId,
                        principalTable: "Item",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Item_Library_LibraryId",
                        column: x => x.LibraryId,
                        principalTable: "Library",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "LibraryFolder",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LibraryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Path = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    InitialScanCompletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_LibraryFolder", x => x.Id);
                    table.ForeignKey(
                        name: "FK_LibraryFolder_Library_LibraryId",
                        column: x => x.LibraryId,
                        principalTable: "Library",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UserLibraryAccess",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    LibraryId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserLibraryAccess", x => new { x.UserId, x.LibraryId });
                    table.ForeignKey(
                        name: "FK_UserLibraryAccess_Library_LibraryId",
                        column: x => x.LibraryId,
                        principalTable: "Library",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_UserLibraryAccess_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ExternalId",
                columns: table => new
                {
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Value = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalId", x => new { x.ItemId, x.Provider });
                    table.ForeignKey(
                        name: "FK_ExternalId_Item_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Item",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ItemImage",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Path = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                    BlurHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ItemImage", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ItemImage_Item_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Item",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaVersion",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Container = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Bitrate = table.Column<long>(type: "bigint", nullable: true),
                    Width = table.Column<int>(type: "integer", nullable: true),
                    Height = table.Column<int>(type: "integer", nullable: true),
                    VideoRange = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    Runtime = table.Column<TimeSpan>(type: "interval", nullable: true),
                    RemovedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaVersion", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaVersion_Item_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Item",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaFile",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MediaVersionId = table.Column<Guid>(type: "uuid", nullable: false),
                    LibraryFolderId = table.Column<Guid>(type: "uuid", nullable: true),
                    Path = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    Size = table.Column<long>(type: "bigint", nullable: false),
                    MTime = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    MissingSince = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaFile", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaFile_LibraryFolder_LibraryFolderId",
                        column: x => x.LibraryFolderId,
                        principalTable: "LibraryFolder",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_MediaFile_MediaVersion_MediaVersionId",
                        column: x => x.MediaVersionId,
                        principalTable: "MediaVersion",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "MediaStream",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    MediaFileId = table.Column<Guid>(type: "uuid", nullable: false),
                    Index = table.Column<int>(type: "integer", nullable: false),
                    Type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Codec = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Language = table.Column<string>(type: "character varying(35)", maxLength: 35, nullable: true),
                    Title = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Channels = table.Column<int>(type: "integer", nullable: true),
                    IsDefault = table.Column<bool>(type: "boolean", nullable: false),
                    IsForced = table.Column<bool>(type: "boolean", nullable: false),
                    ExternalPath = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaStream", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaStream_MediaFile_MediaFileId",
                        column: x => x.MediaFileId,
                        principalTable: "MediaFile",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "User",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-00000000de1e"),
                columns: new[] { "MaxAge", "UnratedPolicy" },
                values: new object[] { null, "Hide" });

            migrationBuilder.CreateIndex(
                name: "IX_ExternalId_Provider_Value",
                table: "ExternalId",
                columns: new[] { "Provider", "Value" });

            migrationBuilder.CreateIndex(
                name: "IX_Item_LibraryId_Kind_SortTitle",
                table: "Item",
                columns: new[] { "LibraryId", "Kind", "SortTitle" });

            migrationBuilder.CreateIndex(
                name: "IX_Item_ParentId_IndexNumber",
                table: "Item",
                columns: new[] { "ParentId", "IndexNumber" });

            migrationBuilder.CreateIndex(
                name: "IX_ItemImage_ItemId_Kind",
                table: "ItemImage",
                columns: new[] { "ItemId", "Kind" });

            migrationBuilder.CreateIndex(
                name: "IX_Job_ActivePerTarget",
                table: "Job",
                columns: new[] { "Kind", "TargetType", "TargetId" },
                unique: true,
                filter: "(\"State\" IN ('Queued', 'WaitingForApproval', 'Running') AND \"Kind\" IN ('library-delete', 'item-purge')) OR (\"State\" = 'Queued' AND \"Kind\" = 'scan')");

            migrationBuilder.CreateIndex(
                name: "IX_Job_State_CreatedAt",
                table: "Job",
                columns: new[] { "State", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Job_TargetType_TargetId",
                table: "Job",
                columns: new[] { "TargetType", "TargetId" });

            migrationBuilder.CreateIndex(
                name: "IX_Library_ArrInstanceId",
                table: "Library",
                column: "ArrInstanceId");

            migrationBuilder.CreateIndex(
                name: "IX_LibraryFolder_LibraryId",
                table: "LibraryFolder",
                column: "LibraryId");

            migrationBuilder.CreateIndex(
                name: "IX_LibraryFolder_Path",
                table: "LibraryFolder",
                column: "Path",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MediaFile_LibraryFolderId",
                table: "MediaFile",
                column: "LibraryFolderId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaFile_MediaVersionId",
                table: "MediaFile",
                column: "MediaVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaFile_Path",
                table: "MediaFile",
                column: "Path",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MediaStream_MediaFileId_Index",
                table: "MediaStream",
                columns: new[] { "MediaFileId", "Index" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaVersion_ItemId",
                table: "MediaVersion",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_UserLibraryAccess_LibraryId",
                table: "UserLibraryAccess",
                column: "LibraryId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExternalId");

            migrationBuilder.DropTable(
                name: "ItemImage");

            migrationBuilder.DropTable(
                name: "Job");

            migrationBuilder.DropTable(
                name: "MediaStream");

            migrationBuilder.DropTable(
                name: "UserLibraryAccess");

            migrationBuilder.DropTable(
                name: "MediaFile");

            migrationBuilder.DropTable(
                name: "LibraryFolder");

            migrationBuilder.DropTable(
                name: "MediaVersion");

            migrationBuilder.DropTable(
                name: "Item");

            migrationBuilder.DropTable(
                name: "Library");

            migrationBuilder.DropTable(
                name: "ArrInstance");

            migrationBuilder.DropColumn(
                name: "MaxAge",
                table: "User");

            migrationBuilder.DropColumn(
                name: "UnratedPolicy",
                table: "User");
        }
    }
}
