using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Humans.Containers.Data.Migrations
{
    /// <inheritdoc />
    public partial class ContainerPlacementEventId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "EventSettingsId",
                table: "container_placements",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_container_placements_EventSettingsId",
                table: "container_placements",
                column: "EventSettingsId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_container_placements_EventSettingsId",
                table: "container_placements");

            migrationBuilder.DropColumn(
                name: "EventSettingsId",
                table: "container_placements");
        }
    }
}
