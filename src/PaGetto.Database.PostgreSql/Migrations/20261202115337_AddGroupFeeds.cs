using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PaGetto.Database.PostgreSql.Migrations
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
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "PushTargetFeedId",
                table: "Feeds",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "FeedGroupMembers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    GroupFeedId = table.Column<Guid>(type: "uuid", nullable: false),
                    MemberFeedId = table.Column<Guid>(type: "uuid", nullable: false),
                    SortOrder = table.Column<int>(type: "integer", nullable: false)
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
