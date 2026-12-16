using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace PaGetto.Database.PostgreSql.Migrations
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
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.AddColumn<int>(
                name: "ReplicationIntervalMinutes",
                table: "Feeds",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ReplicationLastFailed",
                table: "Feeds",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ReplicationLastResult",
                table: "Feeds",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReplicationLastRunUtc",
                table: "Feeds",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReplicationMode",
                table: "Feeds",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReplicationToken",
                table: "Feeds",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReplicationUrl",
                table: "Feeds",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReplicationUsername",
                table: "Feeds",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReplicationWebhookSecret",
                table: "Feeds",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ChangedAtUtc",
                table: "ArtifactVersions",
                type: "timestamp with time zone",
                nullable: false,
                defaultValue: new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified));

            migrationBuilder.CreateTable(
                name: "ReplicatedItems",
                columns: table => new
                {
                    Key = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    FeedId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Item = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Value = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Listed = table.Column<bool>(type: "boolean", nullable: false)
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
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReplicatedItems_FeedId",
                table: "ReplicatedItems",
                column: "FeedId");

            // When existing versions were stored is not known (a mirrored one has the publish date of
            // its upstream), so they count as changed by the upgrade: an export of the changes since
            // an earlier date then has all of them rather than missing some.
            migrationBuilder.Sql("UPDATE \"Packages\" SET \"ChangedAtUtc\" = now();");
            migrationBuilder.Sql("UPDATE \"ArtifactVersions\" SET \"ChangedAtUtc\" = now();");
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
