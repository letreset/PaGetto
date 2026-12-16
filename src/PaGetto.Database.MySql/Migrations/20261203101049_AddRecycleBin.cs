using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaGetto.Database.MySql.Migrations
{
    /// <inheritdoc />
    public partial class AddRecycleBin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // In 1.6.0 this migration failed on its last column, and MySQL doesn't roll back schema changes:
            // remove the columns that attempt added, so a database it left behind can be migrated.
            DropColumnIfExists(migrationBuilder, "Packages", "DeletedAtUtc");
            DropColumnIfExists(migrationBuilder, "Packages", "DeletedBy");
            DropColumnIfExists(migrationBuilder, "ArtifactVersions", "DeletedAtUtc");

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAtUtc",
                table: "Packages",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeletedBy",
                table: "Packages",
                type: "varchar(4000)",
                maxLength: 4000,
                nullable: true,
                collation: "utf8mb4_unicode_ci");

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAtUtc",
                table: "ArtifactVersions",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeletedBy",
                table: "ArtifactVersions",
                type: "text",
                maxLength: 4000,
                nullable: true,
                collation: "utf8mb4_unicode_ci");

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

        private static void DropColumnIfExists(MigrationBuilder migrationBuilder, string table, string column)
        {
            // MySQL has no DROP COLUMN IF EXISTS.
            migrationBuilder.Sql(
                $"""
                SET @pagetto_sql = IF(
                    EXISTS (
                        SELECT 1 FROM `information_schema`.`COLUMNS`
                        WHERE `TABLE_SCHEMA` = DATABASE() AND `TABLE_NAME` = '{table}' AND `COLUMN_NAME` = '{column}'),
                    'ALTER TABLE `{table}` DROP COLUMN `{column}`',
                    'DO 0');
                PREPARE pagetto_statement FROM @pagetto_sql;
                EXECUTE pagetto_statement;
                DEALLOCATE PREPARE pagetto_statement;
                """);
        }
    }
}
