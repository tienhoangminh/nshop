using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Infrastructure.Persistence.Configurations;

public sealed class StockMovementConfiguration : IEntityTypeConfiguration<StockMovement>
{
    public void Configure(EntityTypeBuilder<StockMovement> builder)
    {
        builder.ToTable("stock_movements", table =>
        {
            table.HasCheckConstraint(
                "ck_stock_movements_quantity_nonzero",
                "\"quantity_change\" <> 0");
            table.HasCheckConstraint(
                "ck_stock_movements_additive_types",
                "\"type\" NOT IN ('Receipt', 'TransferIn', 'Return') OR \"quantity_change\" > 0");
            table.HasCheckConstraint(
                "ck_stock_movements_subtractive_types",
                "\"type\" NOT IN ('Dispatch', 'TransferOut') OR \"quantity_change\" < 0");
        });

        builder.HasKey(movement => movement.Id);
        builder.HasIndex(movement => new
            {
                movement.TenantId,
                movement.WarehouseId,
                movement.VariantId,
                movement.OccurredAt
            })
            .HasDatabaseName("ix_stock_movements_tenant_warehouse_variant_time");
        builder.HasIndex(movement => new { movement.TenantId, movement.ReferenceId })
            .HasDatabaseName("ix_stock_movements_tenant_reference");

        builder.Property(movement => movement.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(movement => movement.TenantId).HasColumnName("tenant_id");
        builder.Property(movement => movement.WarehouseId).HasColumnName("warehouse_id");
        builder.Property(movement => movement.VariantId).HasColumnName("variant_id");
        builder.Property(movement => movement.ReferenceId).HasColumnName("reference_id");
        builder.Property(movement => movement.Type)
            .HasColumnName("type")
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired();
        builder.Property(movement => movement.QuantityChange)
            .HasColumnName("quantity_change")
            .HasPrecision(18, 3)
            .IsRequired();
        builder.Property(movement => movement.OccurredAt)
            .HasColumnName("occurred_at")
            .IsRequired();
    }
}
