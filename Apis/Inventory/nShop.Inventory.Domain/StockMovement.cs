namespace nShop.Inventory.Domain;

public sealed class StockMovement
{
    private StockMovement(
        Guid id,
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        StockMovementType type,
        decimal quantityChange,
        Guid referenceId,
        DateTimeOffset occurredAt)
    {
        Id = id;
        TenantId = tenantId;
        WarehouseId = warehouseId;
        VariantId = variantId;
        Type = type;
        QuantityChange = quantityChange;
        ReferenceId = referenceId;
        OccurredAt = occurredAt;
    }

    public Guid Id { get; }
    public Guid TenantId { get; }
    public Guid WarehouseId { get; }
    public Guid VariantId { get; }
    public StockMovementType Type { get; }

    // Positive values add stock; negative values remove it.
    public decimal QuantityChange { get; }
    public Guid ReferenceId { get; }
    public DateTimeOffset OccurredAt { get; }

    public static StockMovement Create(
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        StockMovementType type,
        decimal quantityChange,
        Guid referenceId,
        DateTimeOffset? occurredAt = null)
    {
        ValidateIdentity(tenantId, nameof(tenantId));
        ValidateIdentity(warehouseId, nameof(warehouseId));
        ValidateIdentity(variantId, nameof(variantId));
        ValidateIdentity(referenceId, nameof(referenceId));
        InventoryQuantity.Validate(quantityChange, nameof(quantityChange));
        if (!Enum.IsDefined(type))
        {
            throw new ArgumentOutOfRangeException(nameof(type), "Movement type is not supported.");
        }

        if (quantityChange == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(quantityChange), "Movement quantity change cannot be zero.");
        }

        if (type is StockMovementType.Receipt or StockMovementType.TransferIn or StockMovementType.Return
            && quantityChange < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(quantityChange), $"{type} movements must add stock.");
        }

        if (type is StockMovementType.Dispatch or StockMovementType.TransferOut
            && quantityChange > 0)
        {
            throw new ArgumentOutOfRangeException(nameof(quantityChange), $"{type} movements must remove stock.");
        }

        return new StockMovement(
            Guid.NewGuid(),
            tenantId,
            warehouseId,
            variantId,
            type,
            quantityChange,
            referenceId,
            (occurredAt ?? DateTimeOffset.UtcNow).ToUniversalTime());
    }

    private static void ValidateIdentity(Guid id, string parameterName)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Identity cannot be empty.", parameterName);
        }
    }
}
