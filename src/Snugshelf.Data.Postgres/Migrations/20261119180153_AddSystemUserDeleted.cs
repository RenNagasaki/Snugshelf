using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddSystemUserDeleted : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "User",
                columns: new[] { "Id", "CreatedAt", "Disabled", "DisabledAt", "Email", "IsGuest", "IsSystem", "LastActivityAt", "LastLoginAt", "Locale", "Name", "NameKey", "PasswordHash", "Role", "TokenGeneration", "Version" },
                values: new object[] { new Guid("00000000-0000-7000-8000-00000000de1e"), new DateTimeOffset(new DateTime(2026, 11, 19, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), false, null, null, false, true, null, null, "en", "deleted", "system:deleted", "", "User", 0L, 0L });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "User",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-00000000de1e"));
        }
    }
}
