using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace nShop.Inventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class InitialInventory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "stock_balances",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    variant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    on_hand_quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    reserved_quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stock_balances", x => new { x.tenant_id, x.warehouse_id, x.variant_id });
                    table.CheckConstraint("ck_stock_balances_on_hand_nonnegative", "\"on_hand_quantity\" >= 0");
                    table.CheckConstraint("ck_stock_balances_reserved_nonnegative", "\"reserved_quantity\" >= 0");
                    table.CheckConstraint("ck_stock_balances_reserved_not_above_on_hand", "\"reserved_quantity\" <= \"on_hand_quantity\"");
                });

            migrationBuilder.CreateTable(
                name: "stock_movements",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    variant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    quantity_change = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stock_movements", x => x.id);
                    table.CheckConstraint("ck_stock_movements_additive_types", "\"type\" NOT IN ('Receipt', 'TransferIn', 'Return') OR \"quantity_change\" > 0");
                    table.CheckConstraint("ck_stock_movements_quantity_nonzero", "\"quantity_change\" <> 0");
                    table.CheckConstraint("ck_stock_movements_subtractive_types", "\"type\" NOT IN ('Dispatch', 'TransferOut') OR \"quantity_change\" < 0");
                });

            migrationBuilder.CreateTable(
                name: "stock_reservations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reservation_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    warehouse_id = table.Column<Guid>(type: "uuid", nullable: false),
                    variant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    quantity = table.Column<decimal>(type: "numeric(18,3)", precision: 18, scale: 3, nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    released_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    fulfilled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_stock_reservations", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_stock_reservations_quantity_positive", "\"quantity\" > 0");
                });

            migrationBuilder.CreateIndex(
                name: "ix_stock_movements_tenant_warehouse_variant_time",
                table: "stock_movements",
                columns: new[] { "tenant_id", "warehouse_id", "variant_id", "occurred_at" });

            migrationBuilder.CreateIndex(
                name: "ux_stock_reservations_tenant_request",
                table: "stock_reservations",
                columns: new[] { "tenant_id", "reservation_request_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "stock_balances");

            migrationBuilder.DropTable(
                name: "stock_movements");

            migrationBuilder.DropTable(
                name: "stock_reservations");
        }
    }
}
