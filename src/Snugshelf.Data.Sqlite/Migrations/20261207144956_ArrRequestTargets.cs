using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Sqlite.Migrations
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
        (SELECT json_group_array(json_set(e.""value"", '$.instanceId', lower(l.""ArrInstanceId"")) ORDER BY e.""key"")
         FROM json_each(c.""FilesDeleted"") AS e) AS ""Json""
    FROM ""CleanupCandidate"" AS c
    JOIN ""Library"" AS l ON l.""Id"" = c.""LibraryId""
    WHERE c.""Action"" = 'DeleteViaArr' AND c.""State"" IN ('Executing', 'Failed') AND l.""ArrInstanceId"" IS NOT NULL
)
UPDATE ""CleanupCandidate""
SET ""FilesDeleted"" = (SELECT r.""Json"" FROM ""Rewritten"" AS r WHERE r.""Id"" = ""CleanupCandidate"".""Id"")
WHERE ""Id"" IN (SELECT r.""Id"" FROM ""Rewritten"" AS r WHERE length(r.""Json"") <= 100000);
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

            migrationBuilder.AddColumn<long>(
                name: "ArrOwnershipCheckedAt",
                table: "ServerSettings",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ArrRequestTarget",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    ArrInstanceId = table.Column<Guid>(type: "TEXT", nullable: false),
                    Kind = table.Column<string>(type: "TEXT", maxLength: 16, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Is4K = table.Column<bool>(type: "INTEGER", nullable: false),
                    IsDefault = table.Column<bool>(type: "INTEGER", nullable: false),
                    QualityProfileId = table.Column<int>(type: "INTEGER", nullable: false),
                    RootFolderPath = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    Tags = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    MinimumAvailability = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    SeriesType = table.Column<string>(type: "TEXT", maxLength: 16, nullable: true),
                    SeasonFolders = table.Column<bool>(type: "INTEGER", nullable: true),
                    AnimeQualityProfileId = table.Column<int>(type: "INTEGER", nullable: true),
                    AnimeRootFolderPath = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: true),
                    AnimeTags = table.Column<string>(type: "TEXT", maxLength: 4000, nullable: false),
                    SearchOnAdd = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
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
                type: "TEXT",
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
