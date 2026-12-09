using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddMediaRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AutoApprove",
                table: "User",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "AutoApprove4K",
                table: "User",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "CanRequest",
                table: "User",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "CanRequest4K",
                table: "User",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "CanRequestAdvanced",
                table: "User",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "MovieQuotaDays",
                table: "User",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MovieQuotaLimit",
                table: "User",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ShowQuotaDays",
                table: "User",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ShowQuotaLimit",
                table: "User",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "TagRequestsWithUser",
                table: "ArrRequestTarget",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "MediaRequest",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    TmdbId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    TvdbId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    Title = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    Year = table.Column<int>(type: "integer", nullable: true),
                    PosterPath = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Is4K = table.Column<bool>(type: "boolean", nullable: false),
                    Seasons = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    AiredEpisodes = table.Column<string>(type: "character varying(20000)", maxLength: 20000, nullable: true),
                    AiredEpisodesAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    TargetId = table.Column<Guid>(type: "uuid", nullable: true),
                    QualityProfileId = table.Column<int>(type: "integer", nullable: true),
                    RootFolderPath = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    Tags = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    ArrInstanceId = table.Column<Guid>(type: "uuid", nullable: true),
                    ArrEntryId = table.Column<int>(type: "integer", nullable: true),
                    FailureCode = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    DecidedByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    DeclineReason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    SentAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    AvailableAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    LastCheckedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_MediaRequest", x => x.Id);
                    table.ForeignKey(
                        name: "FK_MediaRequest_ArrInstance_ArrInstanceId",
                        column: x => x.ArrInstanceId,
                        principalTable: "ArrInstance",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_MediaRequest_ArrRequestTarget_TargetId",
                        column: x => x.TargetId,
                        principalTable: "ArrRequestTarget",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_MediaRequest_User_DecidedByUserId",
                        column: x => x.DecidedByUserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_MediaRequest_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "User",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-00000000de1e"),
                columns: new[] { "AutoApprove", "AutoApprove4K", "CanRequest", "CanRequest4K", "CanRequestAdvanced", "MovieQuotaDays", "MovieQuotaLimit", "ShowQuotaDays", "ShowQuotaLimit" },
                values: new object[] { false, false, false, false, false, null, null, null, null });

            // D146: existing non-guest accounts may request standard quality; new rows get it from invite redemption.
            migrationBuilder.Sql(@"UPDATE ""User"" SET ""CanRequest"" = TRUE WHERE NOT ""IsGuest"" AND NOT ""IsSystem"";");

            migrationBuilder.CreateIndex(
                name: "IX_MediaRequest_ArrInstanceId",
                table: "MediaRequest",
                column: "ArrInstanceId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaRequest_DecidedByUserId",
                table: "MediaRequest",
                column: "DecidedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaRequest_Kind_TmdbId",
                table: "MediaRequest",
                columns: new[] { "Kind", "TmdbId" });

            migrationBuilder.CreateIndex(
                name: "IX_MediaRequest_Status",
                table: "MediaRequest",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "IX_MediaRequest_TargetId",
                table: "MediaRequest",
                column: "TargetId");

            migrationBuilder.CreateIndex(
                name: "IX_MediaRequest_UserId_CreatedAt",
                table: "MediaRequest",
                columns: new[] { "UserId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "MediaRequest");

            migrationBuilder.DropColumn(
                name: "AutoApprove",
                table: "User");

            migrationBuilder.DropColumn(
                name: "AutoApprove4K",
                table: "User");

            migrationBuilder.DropColumn(
                name: "CanRequest",
                table: "User");

            migrationBuilder.DropColumn(
                name: "CanRequest4K",
                table: "User");

            migrationBuilder.DropColumn(
                name: "CanRequestAdvanced",
                table: "User");

            migrationBuilder.DropColumn(
                name: "MovieQuotaDays",
                table: "User");

            migrationBuilder.DropColumn(
                name: "MovieQuotaLimit",
                table: "User");

            migrationBuilder.DropColumn(
                name: "ShowQuotaDays",
                table: "User");

            migrationBuilder.DropColumn(
                name: "ShowQuotaLimit",
                table: "User");

            migrationBuilder.DropColumn(
                name: "TagRequestsWithUser",
                table: "ArrRequestTarget");
        }
    }
}
