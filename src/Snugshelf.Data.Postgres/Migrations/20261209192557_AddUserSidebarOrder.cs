using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddUserSidebarOrder : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "SidebarOrder",
                table: "User",
                type: "text",
                nullable: true);

            migrationBuilder.UpdateData(
                table: "User",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-00000000de1e"),
                column: "SidebarOrder",
                value: null);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SidebarOrder",
                table: "User");
        }
    }
}
