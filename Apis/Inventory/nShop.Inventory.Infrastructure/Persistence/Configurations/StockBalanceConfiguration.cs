using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Infrastructure.Persistence.Configurations;

public sealed class StockBalanceConfiguration : IEntityTypeConfiguration<StockBalance>
{
    public void Configure(EntityTypeBuilder<StockBalance> builder)
    {
        builder.ToTable("stock_balances", table =>
        {
            table.HasCheckConstraint("ck_stock_balances_on_hand_nonnegative", "\"on_hand_quantity\" >= 0");
            table.HasCheckConstraint("ck_stock_balances_reserved_nonnegative", "\"reserved_quantity\" >= 0");
            table.HasCheckConstraint(
                "ck_stock_balances_reserved_not_above_on_hand",
                "\"reserved_quantity\" <= \"on_hand_quantity\"");
        });

        builder.HasKey(balance => new { balance.TenantId, balance.WarehouseId, balance.VariantId });
        builder.Property(balance => balance.TenantId).HasColumnName("tenant_id");
        builder.Property(balance => balance.WarehouseId).HasColumnName("warehouse_id");
        builder.Property(balance => balance.VariantId).HasColumnName("variant_id");
        builder.Property(balance => balance.OnHandQuantity)
            .HasColumnName("on_hand_quantity")
            .HasPrecision(18, 3)
            .IsRequired();
        builder.Property(balance => balance.ReservedQuantity)
            .HasColumnName("reserved_quantity")
            .HasPrecision(18, 3)
            .IsRequired();

        builder.Ignore(balance => balance.AvailableQuantity);
    }
}
