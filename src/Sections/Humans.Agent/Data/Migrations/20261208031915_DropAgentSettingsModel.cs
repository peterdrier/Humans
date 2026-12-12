using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Humans.Agent.Data.Migrations
{
    /// <inheritdoc />
    public partial class DropAgentSettingsModel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Model",
                table: "agent_settings");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Model",
                table: "agent_settings",
                type: "character varying(64)",
                maxLength: 64,
                nullable: false,
                defaultValue: "");

            migrationBuilder.UpdateData(
                table: "agent_settings",
                keyColumn: "Id",
                keyValue: 1,
                column: "Model",
                value: "claude-sonnet-4-6");
        }
    }
}
