using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Humans.Roles.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddRoleGoogleGroup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "GoogleGroupPrefix",
                table: "role_definitions",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "GoogleGroupPrefix",
                table: "role_definitions");
        }
    }
}
