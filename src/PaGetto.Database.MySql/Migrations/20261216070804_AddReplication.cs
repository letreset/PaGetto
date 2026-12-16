using System;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaGetto.Database.MySql.Migrations
{
    /// <inheritdoc />
    public partial class AddReplication : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ChangedAtUtc",
                table: "Packages",
                type: "datetime(6)",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<int>(
                name: "ReplicationIntervalMinutes",
                table: "Feeds",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ReplicationLastFailed",
                table: "Feeds",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ReplicationLastResult",
                table: "Feeds",
                type: "varchar(1000)",
                maxLength: 1000,
                nullable: true,
                collation: "utf8mb4_unicode_ci");

            migrationBuilder.AddColumn<DateTime>(
                name: "ReplicationLastRunUtc",
                table: "Feeds",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReplicationMode",
                table: "Feeds",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReplicationToken",
                table: "Feeds",
                type: "varchar(1000)",
                maxLength: 1000,
                nullable: true,
                collation: "utf8mb4_unicode_ci");

            migrationBuilder.AddColumn<string>(
                name: "ReplicationUrl",
                table: "Feeds",
                type: "varchar(1000)",
                maxLength: 1000,
                nullable: true,
                collation: "utf8mb4_unicode_ci");

            migrationBuilder.AddColumn<string>(
                name: "ReplicationUsername",
                table: "Feeds",
                type: "varchar(256)",
                maxLength: 256,
                nullable: true,
                collation: "utf8mb4_unicode_ci");

            migrationBuilder.AddColumn<string>(
                name: "ReplicationWebhookSecret",
                table: "Feeds",
                type: "varchar(256)",
                maxLength: 256,
                nullable: true,
                collation: "utf8mb4_unicode_ci");

            migrationBuilder.AddColumn<DateTime>(
                name: "ChangedAtUtc",
                table: "ArtifactVersions",
                type: "datetime(6)",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.CreateTable(
                name: "ReplicatedItems",
                columns: table => new
                {
                    Key = table.Column<int>(type: "int", nullable: false)
                        .Annotation("MySql:ValueGenerationStrategy", MySqlValueGenerationStrategy.IdentityColumn),
                    FeedId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_unicode_ci"),
                    Item = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_unicode_ci"),
                    Value = table.Column<string>(type: "varchar(128)", maxLength: 128, nullable: false, collation: "utf8mb4_unicode_ci"),
                    Listed = table.Column<bool>(type: "tinyint(1)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReplicatedItems", x => x.Key);
                    table.ForeignKey(
                        name: "FK_ReplicatedItems_Feeds_FeedId",
                        column: x => x.FeedId,
                        principalTable: "Feeds",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("Relational:Collation", "utf8mb4_unicode_ci");

            migrationBuilder.CreateIndex(
                name: "IX_ReplicatedItems_FeedId",
                table: "ReplicatedItems",
                column: "FeedId");

            // When existing versions were stored is not known (a mirrored one has the publish date of
            // its upstream), so they count as changed by the upgrade: an export of the changes since
            // an earlier date then has all of them rather than missing some.
            migrationBuilder.Sql("UPDATE `Packages` SET `ChangedAtUtc` = UTC_TIMESTAMP(6);");
            migrationBuilder.Sql("UPDATE `ArtifactVersions` SET `ChangedAtUtc` = UTC_TIMESTAMP(6);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReplicatedItems");

            migrationBuilder.DropColumn(
                name: "ChangedAtUtc",
                table: "Packages");

            migrationBuilder.DropColumn(
                name: "ReplicationIntervalMinutes",
                table: "Feeds");

            migrationBuilder.DropColumn(
                name: "ReplicationLastFailed",
                table: "Feeds");

            migrationBuilder.DropColumn(
                name: "ReplicationLastResult",
                table: "Feeds");

            migrationBuilder.DropColumn(
                name: "ReplicationLastRunUtc",
                table: "Feeds");

            migrationBuilder.DropColumn(
                name: "ReplicationMode",
                table: "Feeds");

            migrationBuilder.DropColumn(
                name: "ReplicationToken",
                table: "Feeds");

            migrationBuilder.DropColumn(
                name: "ReplicationUrl",
                table: "Feeds");

            migrationBuilder.DropColumn(
                name: "ReplicationUsername",
                table: "Feeds");

            migrationBuilder.DropColumn(
                name: "ReplicationWebhookSecret",
                table: "Feeds");

            migrationBuilder.DropColumn(
                name: "ChangedAtUtc",
                table: "ArtifactVersions");
        }
    }
}
