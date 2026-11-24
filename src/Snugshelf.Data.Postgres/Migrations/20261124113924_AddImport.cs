using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddImport : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "ItemId",
                table: "PlayEvent",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "ImportSourceId",
                table: "PlayEvent",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceItemKey",
                table: "PlayEvent",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceKey",
                table: "PlayEvent",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ImportSource",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    SourceInstanceKey = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    ConfigEncrypted = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: true),
                    PathMappings = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    Platform = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Schedule = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ParallelMode = table.Column<bool>(type: "boolean", nullable: false),
                    MaxImportAgeHours = table.Column<int>(type: "integer", nullable: false),
                    LastRunAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastSuccessAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ArchivedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportSource", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ImportAccountMap",
                columns: table => new
                {
                    ImportSourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceAccountKey = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportAccountMap", x => new { x.ImportSourceId, x.SourceAccountKey });
                    table.ForeignKey(
                        name: "FK_ImportAccountMap_ImportSource_ImportSourceId",
                        column: x => x.ImportSourceId,
                        principalTable: "ImportSource",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ImportAccountMap_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "ImportRun",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ImportSourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    JobId = table.Column<Guid>(type: "uuid", nullable: true),
                    Trigger = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    DryRun = table.Column<bool>(type: "boolean", nullable: false),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Report = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportRun", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ImportRun_ImportSource_ImportSourceId",
                        column: x => x.ImportSourceId,
                        principalTable: "ImportSource",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ImportRun_Job_JobId",
                        column: x => x.JobId,
                        principalTable: "Job",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "ImportSourceItem",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ImportSourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceItemKey = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    SourceLibraryKey = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    MatchedBy = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    SourceExternalIds = table.Column<string>(type: "character varying(8000)", maxLength: 8000, nullable: false),
                    SourcePath = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: true),
                    Title = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Year = table.Column<int>(type: "integer", nullable: true),
                    IdentityHash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    MissingSince = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportSourceItem", x => x.Id);
                    table.CheckConstraint("CK_ImportSourceItem_MatchedHasItem", "(\"Status\" = 'Matched' AND \"ItemId\" IS NOT NULL) OR (\"Status\" <> 'Matched' AND \"ItemId\" IS NULL)");
                    table.ForeignKey(
                        name: "FK_ImportSourceItem_ImportSource_ImportSourceId",
                        column: x => x.ImportSourceId,
                        principalTable: "ImportSource",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ImportSourceItem_Item_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Item",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ImportSourceLibrary",
                columns: table => new
                {
                    ImportSourceId = table.Column<Guid>(type: "uuid", nullable: false),
                    SourceLibraryKey = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    LibraryId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportSourceLibrary", x => new { x.ImportSourceId, x.SourceLibraryKey });
                    table.ForeignKey(
                        name: "FK_ImportSourceLibrary_ImportSource_ImportSourceId",
                        column: x => x.ImportSourceId,
                        principalTable: "ImportSource",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ImportSourceLibrary_Library_LibraryId",
                        column: x => x.LibraryId,
                        principalTable: "Library",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ImportRecord",
                columns: table => new
                {
                    ImportSourceItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Hash = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    ImportedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ImportedPlayOffset = table.Column<int>(type: "integer", nullable: false),
                    LastPlayedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    SourceState = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportRecord", x => new { x.ImportSourceItemId, x.UserId });
                    table.ForeignKey(
                        name: "FK_ImportRecord_ImportSourceItem_ImportSourceItemId",
                        column: x => x.ImportSourceItemId,
                        principalTable: "ImportSourceItem",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ImportRecord_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ImportSourceItemKey",
                columns: table => new
                {
                    ImportSourceItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Provider = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Value = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportSourceItemKey", x => new { x.ImportSourceItemId, x.Provider, x.Value });
                    table.ForeignKey(
                        name: "FK_ImportSourceItemKey_ImportSourceItem_ImportSourceItemId",
                        column: x => x.ImportSourceItemId,
                        principalTable: "ImportSourceItem",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PlayEvent_ImportKey",
                table: "PlayEvent",
                columns: new[] { "ImportSourceId", "UserId", "SourceKey" },
                unique: true,
                filter: "\"ImportSourceId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_PlayEvent_ImportSourceItem",
                table: "PlayEvent",
                columns: new[] { "ImportSourceId", "SourceItemKey", "UserId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_PlayEvent_ImportKeys",
                table: "PlayEvent",
                sql: "(\"Origin\" = 'Import' AND \"ImportSourceId\" IS NOT NULL AND \"SourceKey\" IS NOT NULL AND \"SourceItemKey\" IS NOT NULL) OR (\"Origin\" <> 'Import' AND \"ImportSourceId\" IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PlayEvent_ItemOnlyParkedForImport",
                table: "PlayEvent",
                sql: "\"ItemId\" IS NOT NULL OR \"Origin\" = 'Import'");

            migrationBuilder.CreateIndex(
                name: "IX_ImportAccountMap_UserId",
                table: "ImportAccountMap",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_ImportRecord_UserId",
                table: "ImportRecord",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_ImportRun_ImportSourceId_StartedAt",
                table: "ImportRun",
                columns: new[] { "ImportSourceId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportRun_JobId",
                table: "ImportRun",
                column: "JobId");

            migrationBuilder.CreateIndex(
                name: "IX_ImportSource_Type_SourceInstanceKey",
                table: "ImportSource",
                columns: new[] { "Type", "SourceInstanceKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ImportSourceItem_ImportSourceId_SourceItemKey",
                table: "ImportSourceItem",
                columns: new[] { "ImportSourceId", "SourceItemKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ImportSourceItem_ImportSourceId_SourcePath",
                table: "ImportSourceItem",
                columns: new[] { "ImportSourceId", "SourcePath" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportSourceItem_ImportSourceId_Status",
                table: "ImportSourceItem",
                columns: new[] { "ImportSourceId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportSourceItem_ItemId",
                table: "ImportSourceItem",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_ImportSourceItemKey_Provider_Value",
                table: "ImportSourceItemKey",
                columns: new[] { "Provider", "Value" });

            migrationBuilder.CreateIndex(
                name: "IX_ImportSourceLibrary_LibraryId",
                table: "ImportSourceLibrary",
                column: "LibraryId");

            migrationBuilder.AddForeignKey(
                name: "FK_PlayEvent_ImportSource_ImportSourceId",
                table: "PlayEvent",
                column: "ImportSourceId",
                principalTable: "ImportSource",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_PlayEvent_ImportSource_ImportSourceId",
                table: "PlayEvent");

            migrationBuilder.DropTable(
                name: "ImportAccountMap");

            migrationBuilder.DropTable(
                name: "ImportRecord");

            migrationBuilder.DropTable(
                name: "ImportRun");

            migrationBuilder.DropTable(
                name: "ImportSourceItemKey");

            migrationBuilder.DropTable(
                name: "ImportSourceLibrary");

            migrationBuilder.DropTable(
                name: "ImportSourceItem");

            migrationBuilder.DropTable(
                name: "ImportSource");

            migrationBuilder.DropIndex(
                name: "IX_PlayEvent_ImportKey",
                table: "PlayEvent");

            migrationBuilder.DropIndex(
                name: "IX_PlayEvent_ImportSourceItem",
                table: "PlayEvent");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PlayEvent_ImportKeys",
                table: "PlayEvent");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PlayEvent_ItemOnlyParkedForImport",
                table: "PlayEvent");

            migrationBuilder.DropColumn(
                name: "ImportSourceId",
                table: "PlayEvent");

            migrationBuilder.DropColumn(
                name: "SourceItemKey",
                table: "PlayEvent");

            migrationBuilder.DropColumn(
                name: "SourceKey",
                table: "PlayEvent");

            migrationBuilder.AlterColumn<Guid>(
                name: "ItemId",
                table: "PlayEvent",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
