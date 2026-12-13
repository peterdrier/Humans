using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Humans.Web.Migrations.System
{
    /// <inheritdoc />
    public partial class DropHangfireSchema : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Hand-written by Peter's exception (2026-12-12, peterdrier/Humans#2807): EF never modelled Hangfire's tables.
            migrationBuilder.Sql("DROP SCHEMA IF EXISTS hangfire CASCADE;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
