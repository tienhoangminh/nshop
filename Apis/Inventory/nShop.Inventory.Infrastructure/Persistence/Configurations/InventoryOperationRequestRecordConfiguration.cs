using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace nShop.Inventory.Infrastructure.Persistence.Configurations;

public sealed class InventoryOperationRequestRecordConfiguration
    : IEntityTypeConfiguration<InventoryOperationRequestRecord>
{
    public void Configure(EntityTypeBuilder<InventoryOperationRequestRecord> builder)
    {
        builder.ToTable("inventory_operation_requests", table =>
        {
            table.HasCheckConstraint(
                "ck_inventory_operation_requests_operation_type_nonempty",
                "length(\"operation_type\") > 0");
            table.HasCheckConstraint(
                "ck_inventory_operation_requests_request_hash_length",
                "length(\"request_hash\") = 64");
        });

        builder.HasKey(request => new
        {
            request.TenantId,
            request.OperationType,
            request.IdempotencyKey
        });
        builder.Property(request => request.TenantId).HasColumnName("tenant_id");
        builder.Property(request => request.OperationType)
            .HasColumnName("operation_type")
            .HasMaxLength(32)
            .IsRequired();
        builder.Property(request => request.IdempotencyKey).HasColumnName("idempotency_key");
        builder.Property(request => request.RequestHash)
            .HasColumnName("request_hash")
            .HasMaxLength(64)
            .IsRequired();
        builder.Property(request => request.ResultData).HasColumnName("result_data").IsRequired();
        builder.Property(request => request.CreatedAt).HasColumnName("created_at").IsRequired();
    }
}
