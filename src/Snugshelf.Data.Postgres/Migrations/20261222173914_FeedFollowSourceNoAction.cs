using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Snugshelf.Data.Postgres.Migrations
{
    /// <inheritdoc />
    public partial class FeedFollowSourceNoAction : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_FeedFollow_FeedSource_FeedSourceId",
                table: "FeedFollow");

            migrationBuilder.AddForeignKey(
                name: "FK_FeedFollow_FeedSource_FeedSourceId",
                table: "FeedFollow",
                column: "FeedSourceId",
                principalTable: "FeedSource",
                principalColumn: "Id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_FeedFollow_FeedSource_FeedSourceId",
                table: "FeedFollow");

            migrationBuilder.AddForeignKey(
                name: "FK_FeedFollow_FeedSource_FeedSourceId",
                table: "FeedFollow",
                column: "FeedSourceId",
                principalTable: "FeedSource",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
