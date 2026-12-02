using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaGetto.Database.SqlServer.Migrations
{
    /// <inheritdoc />
    public partial class AddGroupFeeds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsGroup",
                table: "Feeds",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "PushTargetFeedId",
                table: "Feeds",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FeedGroupMembers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    GroupFeedId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MemberFeedId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SortOrder = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FeedGroupMembers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FeedGroupMembers_Feeds_GroupFeedId",
                        column: x => x.GroupFeedId,
                        principalTable: "Feeds",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_FeedGroupMembers_Feeds_MemberFeedId",
                        column: x => x.MemberFeedId,
                        principalTable: "Feeds",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_FeedGroupMembers_GroupFeedId_MemberFeedId",
                table: "FeedGroupMembers",
                columns: new[] { "GroupFeedId", "MemberFeedId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FeedGroupMembers_MemberFeedId",
                table: "FeedGroupMembers",
                column: "MemberFeedId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "FeedGroupMembers");

            migrationBuilder.DropColumn(
                name: "IsGroup",
                table: "Feeds");

            migrationBuilder.DropColumn(
                name: "PushTargetFeedId",
                table: "Feeds");
        }
    }
}
