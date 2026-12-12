using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Humans.Camps.Data.Migrations
{
    /// <inheritdoc />
    public partial class CampingPlans : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "FreeCampingGuide",
                table: "camp_event_settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FreeCampingMapUrl",
                table: "camp_event_settings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FreeWaterUrl",
                table: "camp_event_settings",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "camping_plans",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EventSettingsId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Choice = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Visibility = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    CampMemberId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_camping_plans", x => x.Id);
                    table.ForeignKey(
                        name: "FK_camping_plans_camp_members_CampMemberId",
                        column: x => x.CampMemberId,
                        principalTable: "camp_members",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_camping_plans_CampMemberId",
                table: "camping_plans",
                column: "CampMemberId");

            migrationBuilder.CreateIndex(
                name: "IX_camping_plans_EventSettingsId_UserId",
                table: "camping_plans",
                columns: new[] { "EventSettingsId", "UserId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "camping_plans");

            migrationBuilder.DropColumn(
                name: "FreeCampingGuide",
                table: "camp_event_settings");

            migrationBuilder.DropColumn(
                name: "FreeCampingMapUrl",
                table: "camp_event_settings");

            migrationBuilder.DropColumn(
                name: "FreeWaterUrl",
                table: "camp_event_settings");
        }
    }
}
