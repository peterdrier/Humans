using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Humans.Tickets.Data.Migrations
{
    /// <inheritdoc />
    public partial class TicketParticipationEventId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ticket_event_participations_UserId_Year",
                table: "ticket_event_participations");

            migrationBuilder.AddColumn<Guid>(
                name: "EventSettingsId",
                table: "ticket_event_participations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ticket_event_participations_UserId_EventSettingsId",
                table: "ticket_event_participations",
                columns: new[] { "UserId", "EventSettingsId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ticket_event_participations_UserId_Year",
                table: "ticket_event_participations",
                columns: new[] { "UserId", "Year" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ticket_event_participations_UserId_EventSettingsId",
                table: "ticket_event_participations");

            migrationBuilder.DropIndex(
                name: "IX_ticket_event_participations_UserId_Year",
                table: "ticket_event_participations");

            migrationBuilder.DropColumn(
                name: "EventSettingsId",
                table: "ticket_event_participations");

            migrationBuilder.CreateIndex(
                name: "IX_ticket_event_participations_UserId_Year",
                table: "ticket_event_participations",
                columns: new[] { "UserId", "Year" },
                unique: true);
        }
    }
}
