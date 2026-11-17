using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Infrastructure.Persistence.Configurations;

public sealed class StockReservationConfiguration : IEntityTypeConfiguration<StockReservation>
{
    public void Configure(EntityTypeBuilder<StockReservation> builder)
    {
        builder.ToTable("stock_reservations", table =>
        {
            table.HasCheckConstraint(
                "ck_stock_reservations_quantity_positive",
                "\"quantity\" > 0");
        });

        builder.HasKey(reservation => new { reservation.TenantId, reservation.Id });
        builder.HasIndex(reservation => new { reservation.TenantId, reservation.ReservationRequestId })
            .IsUnique()
            .HasDatabaseName("ux_stock_reservations_tenant_request");
        builder.Property(reservation => reservation.TenantId).HasColumnName("tenant_id");
        builder.Property(reservation => reservation.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(reservation => reservation.ReservationRequestId)
            .HasColumnName("reservation_request_id");
        builder.Property(reservation => reservation.WarehouseId).HasColumnName("warehouse_id");
        builder.Property(reservation => reservation.VariantId).HasColumnName("variant_id");
        builder.Property(reservation => reservation.Quantity)
            .HasColumnName("quantity")
            .HasPrecision(18, 3)
            .IsRequired();
        builder.Property(reservation => reservation.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(16)
            .IsRequired();
        builder.Property(reservation => reservation.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();
        builder.Property(reservation => reservation.UpdatedAt)
            .HasColumnName("updated_at")
            .IsRequired();
        builder.Property(reservation => reservation.ReleasedAt).HasColumnName("released_at");
        builder.Property(reservation => reservation.FulfilledAt).HasColumnName("fulfilled_at");
    }
}
