using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace WarehousePortfolio.Data.Migrations
{
    /// <inheritdoc />
    public partial class SeedTestData : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.InsertData(
                table: "stock_items",
                columns: new[] { "warehouse_id", "sku", "on_hand", "reserved" },
                values: new object[,]
                {
                    { 1, "MUG-1", 10, 0 },
                    { 1, "MUG-2", 5, 0 }
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "stock_items",
                keyColumns: new[] { "warehouse_id", "sku" },
                keyValues: new object[,]
                {
                    { 1, "MUG-1" },
                    { 1, "MUG-2" }
                });
        }
    }
}
