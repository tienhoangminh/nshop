using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace nShop.Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddStockMovementReference : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "reference_id",
                table: "stock_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE stock_movements
                SET reference_id = gen_random_uuid()
                WHERE reference_id IS NULL;
                """);

            migrationBuilder.AlterColumn<Guid>(
                name: "reference_id",
                table: "stock_movements",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_stock_movements_tenant_reference",
                table: "stock_movements",
                columns: new[] { "tenant_id", "reference_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_stock_movements_tenant_reference",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "reference_id",
                table: "stock_movements");
        }
    }
}
