using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;

#nullable disable

namespace Humans.Google.Data.Migrations
{
    /// <inheritdoc />
    public partial class PauseMissingDriveResources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "google_drive_sync_rejections",
                columns: table => new
                {
                    FolderId = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    RejectedAt = table.Column<Instant>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_google_drive_sync_rejections", x => x.FolderId);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "google_drive_sync_rejections");
        }
    }
}
