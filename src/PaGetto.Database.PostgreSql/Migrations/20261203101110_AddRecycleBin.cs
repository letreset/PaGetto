using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaGetto.Database.PostgreSql.Migrations
{
    /// <inheritdoc />
    public partial class AddRecycleBin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAtUtc",
                table: "Packages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeletedBy",
                table: "Packages",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAtUtc",
                table: "ArtifactVersions",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeletedBy",
                table: "ArtifactVersions",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Packages_DeletedAtUtc",
                table: "Packages",
                column: "DeletedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_ArtifactVersions_DeletedAtUtc",
                table: "ArtifactVersions",
                column: "DeletedAtUtc");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Packages_DeletedAtUtc",
                table: "Packages");

            migrationBuilder.DropIndex(
                name: "IX_ArtifactVersions_DeletedAtUtc",
                table: "ArtifactVersions");

            migrationBuilder.DropColumn(
                name: "DeletedAtUtc",
                table: "Packages");

            migrationBuilder.DropColumn(
                name: "DeletedBy",
                table: "Packages");

            migrationBuilder.DropColumn(
                name: "DeletedAtUtc",
                table: "ArtifactVersions");

            migrationBuilder.DropColumn(
                name: "DeletedBy",
                table: "ArtifactVersions");
        }
    }
}
