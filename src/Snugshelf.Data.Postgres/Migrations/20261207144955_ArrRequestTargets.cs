using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class ArrRequestTargets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // D145: before the library link goes, record the old instance on every deleted file of an unfinished
            // DeleteViaArr candidate, in order; a row that would grow past the column stays and fails at runtime.
            migrationBuilder.Sql(@"
WITH ""Rewritten"" AS (
    SELECT c.""Id"" AS ""Id"",
        (SELECT COALESCE(jsonb_agg(e.""value"" || jsonb_build_object('instanceId', l.""ArrInstanceId""::text) ORDER BY e.""ordinality""), '[]'::jsonb)::text
         FROM jsonb_array_elements(c.""FilesDeleted""::jsonb) WITH ORDINALITY AS e(""value"", ""ordinality"")) AS ""Json""
    FROM ""CleanupCandidate"" AS c
    JOIN ""Library"" AS l ON l.""Id"" = c.""LibraryId""
    WHERE c.""Action"" = 'DeleteViaArr' AND c.""State"" IN ('Executing', 'Failed') AND l.""ArrInstanceId"" IS NOT NULL
)
UPDATE ""CleanupCandidate"" AS c
SET ""FilesDeleted"" = r.""Json""
FROM ""Rewritten"" AS r
WHERE r.""Id"" = c.""Id"" AND length(r.""Json"") <= 100000;
");

            migrationBuilder.DropForeignKey(
                name: "FK_Library_ArrInstance_ArrInstanceId",
                table: "Library");

            migrationBuilder.DropIndex(
                name: "IX_Library_ArrInstanceId",
                table: "Library");

            migrationBuilder.DropColumn(
                name: "ArrInstanceId",
                table: "Library");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ArrOwnershipCheckedAt",
                table: "ServerSettings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ArrRequestTarget",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrInstanceId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Is4K = table.Column<bool>(type: "boolean", nullable: false),
                    IsDefault = table.Column<bool>(type: "boolean", nullable: false),
                    QualityProfileId = table.Column<int>(type: "integer", nullable: false),
                    RootFolderPath = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    Tags = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    MinimumAvailability = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    SeriesType = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    SeasonFolders = table.Column<bool>(type: "boolean", nullable: true),
                    AnimeQualityProfileId = table.Column<int>(type: "integer", nullable: true),
                    AnimeRootFolderPath = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: true),
                    AnimeTags = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    SearchOnAdd = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ArrRequestTarget", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ArrRequestTarget_ArrInstance_ArrInstanceId",
                        column: x => x.ArrInstanceId,
                        principalTable: "ArrInstance",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.UpdateData(
                table: "ServerSettings",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-000000000002"),
                column: "ArrOwnershipCheckedAt",
                value: null);

            migrationBuilder.CreateIndex(
                name: "IX_ArrRequestTarget_ArrInstanceId_Name",
                table: "ArrRequestTarget",
                columns: new[] { "ArrInstanceId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ArrRequestTarget_DefaultPerKind",
                table: "ArrRequestTarget",
                columns: new[] { "Kind", "Is4K" },
                unique: true,
                filter: "\"IsDefault\"");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ArrRequestTarget");

            migrationBuilder.DropColumn(
                name: "ArrOwnershipCheckedAt",
                table: "ServerSettings");

            migrationBuilder.AddColumn<Guid>(
                name: "ArrInstanceId",
                table: "Library",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Library_ArrInstanceId",
                table: "Library",
                column: "ArrInstanceId");

            migrationBuilder.AddForeignKey(
                name: "FK_Library_ArrInstance_ArrInstanceId",
                table: "Library",
                column: "ArrInstanceId",
                principalTable: "ArrInstance",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
