using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Humans.Store.Data.Migrations
{
    /// <inheritdoc />
    public partial class StoreEventId : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "EventSettingsId",
                table: "store_products",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "EventSettingsId",
                table: "store_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_store_products_EventSettingsId_IsActive",
                table: "store_products",
                columns: new[] { "EventSettingsId", "IsActive" });

            migrationBuilder.CreateIndex(
                name: "IX_store_orders_EventSettingsId",
                table: "store_orders",
                column: "EventSettingsId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_store_products_EventSettingsId_IsActive",
                table: "store_products");

            migrationBuilder.DropIndex(
                name: "IX_store_orders_EventSettingsId",
                table: "store_orders");

            migrationBuilder.DropColumn(
                name: "EventSettingsId",
                table: "store_products");

            migrationBuilder.DropColumn(
                name: "EventSettingsId",
                table: "store_orders");
        }
    }
}
