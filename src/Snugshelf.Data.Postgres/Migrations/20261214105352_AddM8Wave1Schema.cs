using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class AddM8Wave1Schema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Sections",
                table: "User",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AdminContact",
                table: "ServerSettings",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "Kind",
                table: "SecurityAudit",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(40)",
                oldMaxLength: 40);

            migrationBuilder.CreateTable(
                name: "AddonData",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AddonId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Scope = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    LibraryId = table.Column<Guid>(type: "uuid", nullable: true),
                    ItemId = table.Column<Guid>(type: "uuid", nullable: true),
                    UserId = table.Column<Guid>(type: "uuid", nullable: true),
                    Key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Value = table.Column<string>(type: "text", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AddonData", x => x.Id);
                    table.CheckConstraint("CK_AddonData_ScopeIds", "(\"Scope\" = 'global' AND \"LibraryId\" IS NULL AND \"ItemId\" IS NULL AND \"UserId\" IS NULL) OR (\"Scope\" = 'library' AND \"LibraryId\" IS NOT NULL AND \"ItemId\" IS NULL AND \"UserId\" IS NULL) OR (\"Scope\" = 'item' AND \"LibraryId\" IS NULL AND \"ItemId\" IS NOT NULL AND \"UserId\" IS NULL) OR (\"Scope\" = 'user' AND \"LibraryId\" IS NULL AND \"ItemId\" IS NULL AND \"UserId\" IS NOT NULL) OR (\"Scope\" = 'user-item' AND \"LibraryId\" IS NULL AND \"ItemId\" IS NOT NULL AND \"UserId\" IS NOT NULL)");
                    table.ForeignKey(
                        name: "FK_AddonData_Item_ItemId",
                        column: x => x.ItemId,
                        principalTable: "Item",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AddonData_Library_LibraryId",
                        column: x => x.LibraryId,
                        principalTable: "Library",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_AddonData_User_UserId",
                        column: x => x.UserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "AddonState",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    AddonId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    InstalledVersion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    PendingVersion = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    Enabled = table.Column<bool>(type: "boolean", nullable: false),
                    Status = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    Reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    TrustedPublisherKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    InstalledByUserId = table.Column<Guid>(type: "uuid", nullable: true),
                    StoreSchemaVersion = table.Column<int>(type: "integer", nullable: false),
                    Names = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    Publisher = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    License = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AddonState", x => x.Id);
                    table.CheckConstraint("CK_AddonState_LowercaseId", "\"AddonId\" = lower(\"AddonId\")");
                    table.ForeignKey(
                        name: "FK_AddonState_User_InstalledByUserId",
                        column: x => x.InstalledByUserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "ClientCatalogue",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    Document = table.Column<string>(type: "text", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    LastUsedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClientCatalogue", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "UserBlock",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BlockerUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    BlockedUserId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserBlock", x => x.Id);
                    table.CheckConstraint("CK_UserBlock_NotSelf", "\"BlockerUserId\" <> \"BlockedUserId\"");
                    table.ForeignKey(
                        name: "FK_UserBlock_User_BlockedUserId",
                        column: x => x.BlockedUserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UserBlock_User_BlockerUserId",
                        column: x => x.BlockerUserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.UpdateData(
                table: "ServerSettings",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-000000000002"),
                column: "AdminContact",
                value: null);

            migrationBuilder.UpdateData(
                table: "User",
                keyColumn: "Id",
                keyValue: new Guid("00000000-0000-7000-8000-00000000de1e"),
                column: "Sections",
                value: null);

            migrationBuilder.CreateIndex(
                name: "IX_AddonData_Global",
                table: "AddonData",
                columns: new[] { "AddonId", "Key" },
                unique: true,
                filter: "\"Scope\" = 'global'");

            migrationBuilder.CreateIndex(
                name: "IX_AddonData_Item",
                table: "AddonData",
                columns: new[] { "AddonId", "ItemId", "Key" },
                unique: true,
                filter: "\"Scope\" = 'item'");

            migrationBuilder.CreateIndex(
                name: "IX_AddonData_ItemId",
                table: "AddonData",
                column: "ItemId");

            migrationBuilder.CreateIndex(
                name: "IX_AddonData_Library",
                table: "AddonData",
                columns: new[] { "AddonId", "LibraryId", "Key" },
                unique: true,
                filter: "\"Scope\" = 'library'");

            migrationBuilder.CreateIndex(
                name: "IX_AddonData_LibraryId",
                table: "AddonData",
                column: "LibraryId");

            migrationBuilder.CreateIndex(
                name: "IX_AddonData_User",
                table: "AddonData",
                columns: new[] { "AddonId", "UserId", "Key" },
                unique: true,
                filter: "\"Scope\" = 'user'");

            migrationBuilder.CreateIndex(
                name: "IX_AddonData_UserId",
                table: "AddonData",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_AddonData_UserItem",
                table: "AddonData",
                columns: new[] { "AddonId", "UserId", "ItemId", "Key" },
                unique: true,
                filter: "\"Scope\" = 'user-item'");

            migrationBuilder.CreateIndex(
                name: "IX_AddonState_AddonId",
                table: "AddonState",
                column: "AddonId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AddonState_InstalledByUserId",
                table: "AddonState",
                column: "InstalledByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_ClientCatalogue_Hash",
                table: "ClientCatalogue",
                column: "Hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ClientCatalogue_LastUsedAt",
                table: "ClientCatalogue",
                column: "LastUsedAt");

            migrationBuilder.CreateIndex(
                name: "IX_UserBlock_BlockedUserId",
                table: "UserBlock",
                column: "BlockedUserId");

            migrationBuilder.CreateIndex(
                name: "IX_UserBlock_Pair",
                table: "UserBlock",
                columns: new[] { "BlockerUserId", "BlockedUserId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AddonData");

            migrationBuilder.DropTable(
                name: "AddonState");

            migrationBuilder.DropTable(
                name: "ClientCatalogue");

            migrationBuilder.DropTable(
                name: "UserBlock");

            migrationBuilder.DropColumn(
                name: "Sections",
                table: "User");

            migrationBuilder.DropColumn(
                name: "AdminContact",
                table: "ServerSettings");

            migrationBuilder.AlterColumn<string>(
                name: "Kind",
                table: "SecurityAudit",
                type: "character varying(40)",
                maxLength: 40,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200);
        }
    }
}
