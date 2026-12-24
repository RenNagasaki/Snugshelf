using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Sqlite.Migrations
{
    /// <inheritdoc />
    public partial class AddonInstallation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ContentDigest",
                table: "AddonState",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Contributes",
                table: "AddonState",
                type: "TEXT",
                maxLength: 16000,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PendingAttempts",
                table: "AddonState",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "PendingContentDigest",
                table: "AddonState",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PendingPublisherKey",
                table: "AddonState",
                type: "TEXT",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "PendingUnsignedConfirmed",
                table: "AddonState",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "RemovePending",
                table: "AddonState",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            // Rows from before the installer counted as confirmed (D160). Only here: the model has no default, because
            // EF would treat false as unset (bool sentinel) and write the default instead.
            migrationBuilder.AddColumn<bool>(
                name: "UnsignedConfirmed",
                table: "AddonState",
                type: "INTEGER",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<long>(
                name: "UpdateCheckedAt",
                table: "AddonState",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "UpdateRepositoryId",
                table: "AddonState",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UpdateVersion",
                table: "AddonState",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AddonPublisherKey",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Fingerprint = table.Column<string>(type: "TEXT", maxLength: 64, nullable: false),
                    PublicKey = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: true),
                    TrustedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    TrustedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AddonPublisherKey", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AddonPublisherKey_User_TrustedByUserId",
                        column: x => x.TrustedByUserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "AddonRepository",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "TEXT", nullable: false),
                    Url = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 200, nullable: false),
                    LastCheckedAt = table.Column<long>(type: "INTEGER", nullable: true),
                    LastError = table.Column<string>(type: "TEXT", maxLength: 2000, nullable: true),
                    CreatedAt = table.Column<long>(type: "INTEGER", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "TEXT", nullable: true),
                    Version = table.Column<long>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AddonRepository", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AddonRepository_User_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "User",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AddonState_UpdateRepositoryId",
                table: "AddonState",
                column: "UpdateRepositoryId");

            migrationBuilder.CreateIndex(
                name: "IX_AddonPublisherKey_Fingerprint",
                table: "AddonPublisherKey",
                column: "Fingerprint",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AddonPublisherKey_TrustedByUserId",
                table: "AddonPublisherKey",
                column: "TrustedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_AddonRepository_CreatedByUserId",
                table: "AddonRepository",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_AddonRepository_Url",
                table: "AddonRepository",
                column: "Url",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_AddonState_AddonRepository_UpdateRepositoryId",
                table: "AddonState",
                column: "UpdateRepositoryId",
                principalTable: "AddonRepository",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AddonState_AddonRepository_UpdateRepositoryId",
                table: "AddonState");

            migrationBuilder.DropTable(
                name: "AddonPublisherKey");

            migrationBuilder.DropTable(
                name: "AddonRepository");

            migrationBuilder.DropIndex(
                name: "IX_AddonState_UpdateRepositoryId",
                table: "AddonState");

            migrationBuilder.DropColumn(
                name: "ContentDigest",
                table: "AddonState");

            migrationBuilder.DropColumn(
                name: "Contributes",
                table: "AddonState");

            migrationBuilder.DropColumn(
                name: "PendingAttempts",
                table: "AddonState");

            migrationBuilder.DropColumn(
                name: "PendingContentDigest",
                table: "AddonState");

            migrationBuilder.DropColumn(
                name: "PendingPublisherKey",
                table: "AddonState");

            migrationBuilder.DropColumn(
                name: "PendingUnsignedConfirmed",
                table: "AddonState");

            migrationBuilder.DropColumn(
                name: "RemovePending",
                table: "AddonState");

            migrationBuilder.DropColumn(
                name: "UnsignedConfirmed",
                table: "AddonState");

            migrationBuilder.DropColumn(
                name: "UpdateCheckedAt",
                table: "AddonState");

            migrationBuilder.DropColumn(
                name: "UpdateRepositoryId",
                table: "AddonState");

            migrationBuilder.DropColumn(
                name: "UpdateVersion",
                table: "AddonState");
        }
    }
}
