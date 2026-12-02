using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaGetto.Database.MySql.Migrations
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
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "PushTargetFeedId",
                table: "Feeds",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.CreateTable(
                name: "FeedGroupMembers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    GroupFeedId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    MemberFeedId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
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
                })
                .Annotation("Relational:Collation", "utf8mb4_unicode_ci");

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
