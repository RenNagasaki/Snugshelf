using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class WidenImportSourceType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // SQLite does not enforce the column length, so the guard keeps rows the old model could not address.
            migrationBuilder.Sql("""
                CREATE TEMP TABLE "WidenImportSourceTypeDownGuard" ("Rows" INTEGER NOT NULL, CONSTRAINT "WidenImportSourceTypeDownGuard" CHECK ("Rows" = 0));
                INSERT INTO "WidenImportSourceTypeDownGuard" ("Rows")
                SELECT COUNT(*) FROM "ImportSource" WHERE length("Type") > 32;
                DROP TABLE "WidenImportSourceTypeDownGuard";
                """);
        }
    }
}
