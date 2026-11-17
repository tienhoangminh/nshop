namespace nShop.Inventory.Domain;

public sealed class StockBalance
{
    private StockBalance(Guid tenantId, Guid warehouseId, Guid variantId, decimal onHandQuantity)
    {
        TenantId = tenantId;
        WarehouseId = warehouseId;
        VariantId = variantId;
        OnHandQuantity = onHandQuantity;
    }

    public Guid TenantId { get; }
    public Guid WarehouseId { get; }
    public Guid VariantId { get; }
    public decimal OnHandQuantity { get; private set; }
    public decimal ReservedQuantity { get; private set; }
    public decimal AvailableQuantity => OnHandQuantity - ReservedQuantity;

    public static StockBalance Create(
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        decimal onHandQuantity = 0)
    {
        ValidateIdentity(tenantId, nameof(tenantId));
        ValidateIdentity(warehouseId, nameof(warehouseId));
        ValidateIdentity(variantId, nameof(variantId));
        InventoryQuantity.Validate(onHandQuantity, nameof(onHandQuantity));

        if (onHandQuantity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(onHandQuantity), "On-hand quantity cannot be negative.");
        }

        return new StockBalance(tenantId, warehouseId, variantId, onHandQuantity);
    }

    public void Reserve(decimal quantity)
    {
        ValidatePositiveQuantity(quantity);
        if (quantity > AvailableQuantity)
        {
            throw new InvalidOperationException("Cannot reserve more than the available quantity.");
        }

        ReservedQuantity += quantity;
    }

    public void ReleaseReservation(decimal quantity)
    {
        ValidatePositiveQuantity(quantity);
        if (quantity > ReservedQuantity)
        {
            throw new InvalidOperationException("Cannot release more than the reserved quantity.");
        }

        ReservedQuantity -= quantity;
    }

    public StockMovement FulfillReservation(
        decimal quantity,
        Guid? reservationId = null,
        DateTimeOffset? occurredAt = null)
    {
        ValidatePositiveQuantity(quantity);
        if (quantity > ReservedQuantity)
        {
            throw new InvalidOperationException("Cannot fulfill more than the reserved quantity.");
        }

        var movement = StockMovement.Create(
            TenantId,
            WarehouseId,
            VariantId,
            StockMovementType.Dispatch,
            -quantity,
            reservationId ?? Guid.NewGuid(),
            occurredAt);

        OnHandQuantity -= quantity;
        ReservedQuantity -= quantity;
        return movement;
    }

    public StockMovement Receive(
        decimal quantity,
        Guid? referenceId = null,
        DateTimeOffset? occurredAt = null) =>
        ApplyMovement(StockMovementType.Receipt, ValidatePositiveQuantity(quantity), referenceId, occurredAt);

    public StockMovement Adjust(
        decimal quantityChange,
        Guid? referenceId = null,
        DateTimeOffset? occurredAt = null) =>
        ApplyMovement(StockMovementType.Adjustment, ValidateNonZeroQuantityChange(quantityChange), referenceId, occurredAt);

    public StockMovement TransferIn(
        decimal quantity,
        Guid? referenceId = null,
        DateTimeOffset? occurredAt = null) =>
        ApplyMovement(StockMovementType.TransferIn, ValidatePositiveQuantity(quantity), referenceId, occurredAt);

    public StockMovement TransferOut(
        decimal quantity,
        Guid? referenceId = null,
        DateTimeOffset? occurredAt = null) =>
        ApplyMovement(StockMovementType.TransferOut, -ValidatePositiveQuantity(quantity), referenceId, occurredAt);

    public StockMovement ReceiveReturn(
        decimal quantity,
        Guid? referenceId = null,
        DateTimeOffset? occurredAt = null) =>
        ApplyMovement(StockMovementType.Return, ValidatePositiveQuantity(quantity), referenceId, occurredAt);

    private StockMovement ApplyMovement(
        StockMovementType type,
        decimal quantityChange,
        Guid? referenceId,
        DateTimeOffset? occurredAt)
    {
        var newOnHandQuantity = OnHandQuantity + quantityChange;
        InventoryQuantity.Validate(newOnHandQuantity, nameof(quantityChange));
        if (newOnHandQuantity < ReservedQuantity)
        {
            throw new InvalidOperationException("A stock movement cannot reduce on-hand quantity below reserved quantity.");
        }

        var movement = StockMovement.Create(
            TenantId,
            WarehouseId,
            VariantId,
            type,
            quantityChange,
            referenceId ?? Guid.NewGuid(),
            occurredAt);

        OnHandQuantity = newOnHandQuantity;
        return movement;
    }

    private static decimal ValidatePositiveQuantity(decimal quantity)
    {
        InventoryQuantity.Validate(quantity, nameof(quantity));
        if (quantity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(quantity), "Quantity must be greater than zero.");
        }

        return quantity;
    }

    private static decimal ValidateNonZeroQuantityChange(decimal quantityChange)
    {
        InventoryQuantity.Validate(quantityChange, nameof(quantityChange));
        if (quantityChange == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(quantityChange), "Quantity change cannot be zero.");
        }

        return quantityChange;
    }

    private static void ValidateIdentity(Guid id, string parameterName)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Identity cannot be empty.", parameterName);
        }
    }
}
