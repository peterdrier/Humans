using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Humans.Shifts.Data.Migrations
{
    /// <inheritdoc />
    public partial class DropEventSettingsDeadColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "GlobalVolunteerCap",
                table: "shift_event_settings");

            migrationBuilder.DropColumn(
                name: "ReminderLeadTimeHours",
                table: "shift_event_settings");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "GlobalVolunteerCap",
                table: "shift_event_settings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReminderLeadTimeHours",
                table: "shift_event_settings",
                type: "integer",
                nullable: false,
                defaultValue: 0);
        }
    }
}
