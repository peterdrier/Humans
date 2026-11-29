using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Humans.Audit.Data.Migrations
{
    /// <inheritdoc />
    public partial class DropLegacyGoogleSyncColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_audit_log_entries_ResourceId",
                table: "audit_log_entries");

            migrationBuilder.DropColumn(
                name: "ErrorMessage",
                table: "audit_log_entries");

            migrationBuilder.DropColumn(
                name: "ResourceId",
                table: "audit_log_entries");

            migrationBuilder.DropColumn(
                name: "Role",
                table: "audit_log_entries");

            migrationBuilder.DropColumn(
                name: "Success",
                table: "audit_log_entries");

            migrationBuilder.DropColumn(
                name: "SyncSource",
                table: "audit_log_entries");

            migrationBuilder.DropColumn(
                name: "UserEmail",
                table: "audit_log_entries");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ErrorMessage",
                table: "audit_log_entries",
                type: "character varying(4000)",
                maxLength: 4000,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ResourceId",
                table: "audit_log_entries",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Role",
                table: "audit_log_entries",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Success",
                table: "audit_log_entries",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SyncSource",
                table: "audit_log_entries",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UserEmail",
                table: "audit_log_entries",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_audit_log_entries_ResourceId",
                table: "audit_log_entries",
                column: "ResourceId");
        }
    }
}
