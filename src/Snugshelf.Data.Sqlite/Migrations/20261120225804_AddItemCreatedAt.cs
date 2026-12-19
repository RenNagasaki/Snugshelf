using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddItemCreatedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "CreatedAt",
                table: "Item",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0L);

            // Bestand: Anlage unbekannt, AddedAt ist die beste Näherung (D67, Item.CreatedAt).
            migrationBuilder.Sql("UPDATE \"Item\" SET \"CreatedAt\" = \"AddedAt\";");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CreatedAt",
                table: "Item");
        }
    }
}
