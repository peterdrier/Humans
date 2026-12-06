using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;

#nullable disable

namespace Humans.Governance.Data.Migrations
{
    /// <inheritdoc />
    public partial class GeneralAssemblyAgenda : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "AgendaOrder",
                table: "governance_assembly_votes",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "GeneralAssemblyId",
                table: "governance_assembly_votes",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "governance_general_assemblies",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    StartsAt = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    Location = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    Intro = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    AnnouncedAt = table.Column<Instant>(type: "timestamp with time zone", nullable: true),
                    CreatedAt = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<Instant>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_governance_general_assemblies", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_governance_assembly_votes_GeneralAssemblyId",
                table: "governance_assembly_votes",
                column: "GeneralAssemblyId");

            migrationBuilder.AddForeignKey(
                name: "FK_governance_assembly_votes_governance_general_assemblies_Gen~",
                table: "governance_assembly_votes",
                column: "GeneralAssemblyId",
                principalTable: "governance_general_assemblies",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_governance_assembly_votes_governance_general_assemblies_Gen~",
                table: "governance_assembly_votes");

            migrationBuilder.DropTable(
                name: "governance_general_assemblies");

            migrationBuilder.DropIndex(
                name: "IX_governance_assembly_votes_GeneralAssemblyId",
                table: "governance_assembly_votes");

            migrationBuilder.DropColumn(
                name: "AgendaOrder",
                table: "governance_assembly_votes");

            migrationBuilder.DropColumn(
                name: "GeneralAssemblyId",
                table: "governance_assembly_votes");
        }
    }
}
