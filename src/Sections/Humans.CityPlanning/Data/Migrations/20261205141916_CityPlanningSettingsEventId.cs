using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Humans.CityPlanning.Data.Migrations
{
    /// <inheritdoc />
    public partial class CityPlanningSettingsEventId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_city_settings_Year",
                table: "city_settings");

            migrationBuilder.AddColumn<Guid>(
                name: "EventSettingsId",
                table: "city_settings",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_city_settings_EventSettingsId",
                table: "city_settings",
                column: "EventSettingsId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_city_settings_Year",
                table: "city_settings",
                column: "Year");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_city_settings_EventSettingsId",
                table: "city_settings");

            migrationBuilder.DropIndex(
                name: "IX_city_settings_Year",
                table: "city_settings");

            migrationBuilder.DropColumn(
                name: "EventSettingsId",
                table: "city_settings");

            migrationBuilder.CreateIndex(
                name: "IX_city_settings_Year",
                table: "city_settings",
                column: "Year",
                unique: true);
        }
    }
}
