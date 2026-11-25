using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddCleanup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Job_ActivePerTarget",
                table: "Job");

            migrationBuilder.AddColumn<int>(
                name: "MaxKeepMarks",
                table: "User",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SeriesStatus",
                table: "Item",
                type: "character varying(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CleanupRule",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    NameKey = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    DryRun = table.Column<bool>(type: "boolean", nullable: false),
                    DryRunReason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    ArmedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    UserSet = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ExcludeGuests = table.Column<bool>(type: "boolean", nullable: false),
                    ActivePlaybackDays = table.Column<int>(type: "integer", nullable: false),
                    ExcludeContinuing = table.Column<bool>(type: "boolean", nullable: false),
                    Scope = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Conditions = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false),
                    Action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    GraceDays = table.Column<int>(type: "integer", nullable: false),
                    Schedule = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    MaxItemsPerRun = table.Column<int>(type: "integer", nullable: true),
                    MaxBytesPerRun = table.Column<long>(type: "bigint", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CleanupRule", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "KeepMark",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Locked = table.Column<bool>(type: "boolean", nullable: false),
                    Reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KeepMark", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KeepMark_Item_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Item",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_KeepMark_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CleanupRuleLibrary",
                columns: table => new
                {
                    RuleId = table.Column<Guid>(type: "uuid", nullable: false),
                    LibraryId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CleanupRuleLibrary", x => new { x.RuleId, x.LibraryId });
                    table.ForeignKey(
                        name: "FK_CleanupRuleLibrary_CleanupRule_RuleId",
                        column: x => x.RuleId,
                        principalTable: "CleanupRule",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CleanupRuleLibrary_Library_LibraryId",
                        column: x => x.LibraryId,
                        principalTable: "Library",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CleanupRuleUser",
                columns: table => new
                {
                    RuleId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Mode = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CleanupRuleUser", x => new { x.RuleId, x.UserId });
                    table.ForeignKey(
                        name: "FK_CleanupRuleUser_CleanupRule_RuleId",
                        column: x => x.RuleId,
                        principalTable: "CleanupRule",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CleanupRuleUser_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CleanupRun",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    RuleId = table.Column<Guid>(type: "uuid", nullable: true),
                    JobId = table.Column<Guid>(type: "uuid", nullable: true),
                    Trigger = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    DryRun = table.Column<bool>(type: "boolean", nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    PausedReason = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    Items = table.Column<int>(type: "integer", nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    Matched = table.Column<int>(type: "integer", nullable: false),
                    StartedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    FinishedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CleanupRun", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CleanupRun_CleanupRule_RuleId",
                        column: x => x.RuleId,
                        principalTable: "CleanupRule",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CleanupRun_Job_JobId",
                        column: x => x.JobId,
                        principalTable: "Job",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "CleanupCandidate",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    MediaVersionId = table.Column<Guid>(type: "uuid", nullable: true),
                    LibraryId = table.Column<Guid>(type: "uuid", nullable: false),
                    State = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ReleasedReason = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    DeleteAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Step = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    FilesDeleted = table.Column<string>(type: "character varying(100000)", maxLength: 100000, nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    LastError = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    RunId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CleanupCandidate", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CleanupCandidate_CleanupRun_RunId",
                        column: x => x.RunId,
                        principalTable: "CleanupRun",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CleanupCandidate_Item_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Item",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CleanupCandidate_Library_LibraryId",
                        column: x => x.LibraryId,
                        principalTable: "Library",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CleanupCandidate_MediaVersion_MediaVersionId",
                        column: x => x.MediaVersionId,
                        principalTable: "MediaVersion",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CleanupRunItem",
                columns: table => new
                {
                    RunId = table.Column<Guid>(type: "uuid", nullable: false),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    MediaVersionId = table.Column<Guid>(type: "uuid", nullable: true),
                    Title = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    Action = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CleanupRunItem", x => new { x.RunId, x.ItemId });
                    table.ForeignKey(
                        name: "FK_CleanupRunItem_CleanupRun_RunId",
                        column: x => x.RunId,
                        principalTable: "CleanupRun",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ArrUnmonitorPending",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    ArrIds = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false),
                    LibraryId = table.Column<Guid>(type: "uuid", nullable: true),
                    CandidateId = table.Column<Guid>(type: "uuid", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LastError = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArrUnmonitorPending", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArrUnmonitorPending_ArrInstance_ArrInstanceId",
                        column: x => x.ArrInstanceId,
                        principalTable: "ArrInstance",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ArrUnmonitorPending_CleanupCandidate_CandidateId",
                        column: x => x.CandidateId,
                        principalTable: "CleanupCandidate",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_ArrUnmonitorPending_Library_LibraryId",
                        column: x => x.LibraryId,
                        principalTable: "Library",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "CleanupAuditEntry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CandidateId = table.Column<Guid>(type: "uuid", nullable: true),
                    RunId = table.Column<Guid>(type: "uuid", nullable: true),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    Action = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    Bytes = table.Column<long>(type: "bigint", nullable: false),
                    ActorId = table.Column<Guid>(type: "uuid", nullable: true),
                    At = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Detail = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CleanupAuditEntry", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CleanupAuditEntry_CleanupCandidate_CandidateId",
                        column: x => x.CandidateId,
                        principalTable: "CleanupCandidate",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CleanupAuditEntry_CleanupRun_RunId",
                        column: x => x.RunId,
                        principalTable: "CleanupRun",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_CleanupAuditEntry_User_ActorId",
                        column: x => x.ActorId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "CleanupCandidateRule",
                columns: table => new
                {
                    CandidateId = table.Column<Guid>(type: "uuid", nullable: false),
                    RuleId = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CleanupCandidateRule", x => new { x.CandidateId, x.RuleId });
                    table.ForeignKey(
                        name: "FK_CleanupCandidateRule_CleanupCandidate_CandidateId",
                        column: x => x.CandidateId,
                        principalTable: "CleanupCandidate",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CleanupCandidateRule_CleanupRule_RuleId",
                        column: x => x.RuleId,
                        principalTable: "CleanupRule",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TrashEntry",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    LibraryFolderId = table.Column<Guid>(type: "uuid", nullable: false),
                    CandidateId = table.Column<Guid>(type: "uuid", nullable: true),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    MediaFileId = table.Column<Guid>(type: "uuid", nullable: true),
                    Title = table.Column<string>(type: "character varying(512)", maxLength: 512, nullable: false),
                    OriginalPath = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false),
                    TrashPath = table.Column<string>(type: "character varying(4096)", maxLength: 4096, nullable: false),
                    Size = table.Column<long>(type: "bigint", nullable: false),
                    DeletedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    RestoredAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    PurgedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TrashEntry", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TrashEntry_CleanupCandidate_CandidateId",
                        column: x => x.CandidateId,
                        principalTable: "CleanupCandidate",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_TrashEntry_LibraryFolder_LibraryFolderId",
                        column: x => x.LibraryFolderId,
                        principalTable: "LibraryFolder",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.UpdateData(
                table: "User",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-00000000de1e"),
                column: "MaxKeepMarks",
                value: null);

            migrationBuilder.CreateIndex(
                name: "IX_Job_ActivePerTarget",
                table: "Job",
                columns: new[] { "Kind", "TargetType", "TargetId" },
                unique: true,
                filter: "(\"State\" IN ('Queued', 'WaitingForApproval', 'Running') AND \"Kind\" IN ('cleanup-run', 'item-purge', 'library-delete')) OR (\"State\" = 'Queued' AND \"Kind\" = 'scan')");

            migrationBuilder.CreateIndex(
                name: "IX_ArrUnmonitorPending_ArrInstanceId",
                table: "ArrUnmonitorPending",
                column: "ArrInstanceId");

            migrationBuilder.CreateIndex(
                name: "IX_ArrUnmonitorPending_CandidateId",
                table: "ArrUnmonitorPending",
                column: "CandidateId");

            migrationBuilder.CreateIndex(
                name: "IX_ArrUnmonitorPending_LibraryId",
                table: "ArrUnmonitorPending",
                column: "LibraryId");

            migrationBuilder.CreateIndex(
                name: "IX_CleanupAuditEntry_ActorId",
                table: "CleanupAuditEntry",
                column: "ActorId");

            migrationBuilder.CreateIndex(
                name: "IX_CleanupAuditEntry_At",
                table: "CleanupAuditEntry",
                column: "At");

            migrationBuilder.CreateIndex(
                name: "IX_CleanupAuditEntry_CandidateId",
                table: "CleanupAuditEntry",
                column: "CandidateId");

            migrationBuilder.CreateIndex(
                name: "IX_CleanupAuditEntry_RunId",
                table: "CleanupAuditEntry",
                column: "RunId");

            migrationBuilder.CreateIndex(
                name: "IX_CleanupCandidate_ActivePerItem",
                table: "CleanupCandidate",
                column: "ItemId",
                unique: true,
                filter: "\"MediaVersionId\" IS NULL AND \"State\" IN ('Pending', 'Executing')");

            migrationBuilder.CreateIndex(
                name: "IX_CleanupCandidate_ActivePerVersion",
                table: "CleanupCandidate",
                column: "MediaVersionId",
                unique: true,
                filter: "\"MediaVersionId\" IS NOT NULL AND \"State\" IN ('Pending', 'Executing')");

            migrationBuilder.CreateIndex(
                name: "IX_CleanupCandidate_ItemId",
                table: "CleanupCandidate",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_CleanupCandidate_LibraryId_State",
                table: "CleanupCandidate",
                columns: new[] { "LibraryId", "State" });

            migrationBuilder.CreateIndex(
                name: "IX_CleanupCandidate_MediaVersionId",
                table: "CleanupCandidate",
                column: "MediaVersionId");

            migrationBuilder.CreateIndex(
                name: "IX_CleanupCandidate_RunId",
                table: "CleanupCandidate",
                column: "RunId");

            migrationBuilder.CreateIndex(
                name: "IX_CleanupCandidate_State_DeleteAt",
                table: "CleanupCandidate",
                columns: new[] { "State", "DeleteAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CleanupCandidateRule_RuleId",
                table: "CleanupCandidateRule",
                column: "RuleId");

            migrationBuilder.CreateIndex(
                name: "IX_CleanupRule_NameKey",
                table: "CleanupRule",
                column: "NameKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CleanupRuleLibrary_LibraryId",
                table: "CleanupRuleLibrary",
                column: "LibraryId");

            migrationBuilder.CreateIndex(
                name: "IX_CleanupRuleUser_UserId",
                table: "CleanupRuleUser",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_CleanupRun_JobId",
                table: "CleanupRun",
                column: "JobId");

            migrationBuilder.CreateIndex(
                name: "IX_CleanupRun_PausedPerRule",
                table: "CleanupRun",
                column: "RuleId",
                unique: true,
                filter: "\"State\" = 'Paused'");

            migrationBuilder.CreateIndex(
                name: "IX_CleanupRun_RuleId_StartedAt",
                table: "CleanupRun",
                columns: new[] { "RuleId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_CleanupRun_State_FinishedAt",
                table: "CleanupRun",
                columns: new[] { "State", "FinishedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_KeepMark_ExpiresAt",
                table: "KeepMark",
                column: "ExpiresAt");

            migrationBuilder.CreateIndex(
                name: "IX_KeepMark_LockedPerItem",
                table: "KeepMark",
                column: "ItemId",
                unique: true,
                filter: "\"Locked\"");

            migrationBuilder.CreateIndex(
                name: "IX_KeepMark_PerUser",
                table: "KeepMark",
                columns: new[] { "ItemId", "UserId" },
                unique: true,
                filter: "NOT \"Locked\"");

            migrationBuilder.CreateIndex(
                name: "IX_KeepMark_UserId",
                table: "KeepMark",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_TrashEntry_CandidateId",
                table: "TrashEntry",
                column: "CandidateId");

            migrationBuilder.CreateIndex(
                name: "IX_TrashEntry_LibraryFolderId",
                table: "TrashEntry",
                column: "LibraryFolderId");

            migrationBuilder.CreateIndex(
                name: "IX_TrashEntry_MediaFileId",
                table: "TrashEntry",
                column: "MediaFileId");

            migrationBuilder.CreateIndex(
                name: "IX_TrashEntry_PurgedAt_RestoredAt",
                table: "TrashEntry",
                columns: new[] { "PurgedAt", "RestoredAt" });

            // Gäste-Kontingent (D106 (9)): vorhandene Gäste bekommen 20, null bleibt für alle anderen unbegrenzt (D39).
            migrationBuilder.Sql("UPDATE \"User\" SET \"MaxKeepMarks\" = 20 WHERE \"IsGuest\" AND \"MaxKeepMarks\" IS NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ArrUnmonitorPending");

            migrationBuilder.DropTable(
                name: "CleanupAuditEntry");

            migrationBuilder.DropTable(
                name: "CleanupCandidateRule");

            migrationBuilder.DropTable(
                name: "CleanupRuleLibrary");

            migrationBuilder.DropTable(
                name: "CleanupRuleUser");

            migrationBuilder.DropTable(
                name: "CleanupRunItem");

            migrationBuilder.DropTable(
                name: "KeepMark");

            migrationBuilder.DropTable(
                name: "TrashEntry");

            migrationBuilder.DropTable(
                name: "CleanupCandidate");

            migrationBuilder.DropTable(
                name: "CleanupRun");

            migrationBuilder.DropTable(
                name: "CleanupRule");

            migrationBuilder.DropIndex(
                name: "IX_Job_ActivePerTarget",
                table: "Job");

            migrationBuilder.DropColumn(
                name: "MaxKeepMarks",
                table: "User");

            migrationBuilder.DropColumn(
                name: "SeriesStatus",
                table: "Item");

            migrationBuilder.CreateIndex(
                name: "IX_Job_ActivePerTarget",
                table: "Job",
                columns: new[] { "Kind", "TargetType", "TargetId" },
                unique: true,
                filter: "(\"State\" IN ('Queued', 'WaitingForApproval', 'Running') AND \"Kind\" IN ('library-delete', 'item-purge')) OR (\"State\" = 'Queued' AND \"Kind\" = 'scan')");
        }
    }
}
