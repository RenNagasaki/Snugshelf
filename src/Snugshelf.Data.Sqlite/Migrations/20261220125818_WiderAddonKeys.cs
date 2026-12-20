using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class WiderAddonKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // SQLite keeps TEXT without a length; the wider limits only change the model.
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Refuses like Postgres: values the old limits do not fit would break the old code's assumptions.
            migrationBuilder.Sql("""
                CREATE TEMP TABLE "WiderAddonKeysDownGuard" ("Long" INTEGER NOT NULL CHECK ("Long" = 0));
                INSERT INTO "WiderAddonKeysDownGuard" ("Long")
                SELECT (SELECT COUNT(*) FROM "UserNotification" WHERE length("Kind") > 32)
                    + (SELECT COUNT(*) FROM "User" WHERE length("NotificationPrefs") > 2000);
                DROP TABLE "WiderAddonKeysDownGuard";
                """);
        }
    }
}
