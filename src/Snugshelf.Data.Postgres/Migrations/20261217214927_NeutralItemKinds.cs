using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class NeutralItemKinds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE "Item" SET "Kind" = 'movie' WHERE "Kind" = 'Movie';
                UPDATE "Item" SET "Kind" = 'show' WHERE "Kind" = 'Show';
                UPDATE "Item" SET "Kind" = 'season' WHERE "Kind" = 'Season';
                UPDATE "Item" SET "Kind" = 'episode' WHERE "Kind" = 'Episode';
                UPDATE "Item" SET "Kind" = 'clip' WHERE "Kind" = 'Clip';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE "Item" SET "Kind" = 'Movie' WHERE "Kind" = 'movie';
                UPDATE "Item" SET "Kind" = 'Show' WHERE "Kind" = 'show';
                UPDATE "Item" SET "Kind" = 'Season' WHERE "Kind" = 'season';
                UPDATE "Item" SET "Kind" = 'Episode' WHERE "Kind" = 'episode';
                UPDATE "Item" SET "Kind" = 'Clip' WHERE "Kind" = 'clip';
                """);
        }
    }
}
