using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class WidenImportSourceType : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "Type",
                table: "ImportSource",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(32)",
                oldMaxLength: 32);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                  IF EXISTS (SELECT 1 FROM "ImportSource" WHERE length("Type") > 32) THEN
                    RAISE EXCEPTION 'WidenImportSourceType cannot be reverted: an import source type is longer than 32 characters';
                  END IF;
                END $$;
                """);

            migrationBuilder.AlterColumn<string>(
                name: "Type",
                table: "ImportSource",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200);
        }
    }
}
