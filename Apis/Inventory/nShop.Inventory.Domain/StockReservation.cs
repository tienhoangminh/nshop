namespace nShop.Inventory.Domain;

public sealed class StockReservation
{
    private StockReservation(
        Guid id,
        Guid reservationRequestId,
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        decimal quantity,
        DateTimeOffset createdAt)
    {
        Id = id;
        ReservationRequestId = reservationRequestId;
        TenantId = tenantId;
        WarehouseId = warehouseId;
        VariantId = variantId;
        Quantity = quantity;
        CreatedAt = createdAt;
        UpdatedAt = createdAt;
    }

    public Guid Id { get; }
    public Guid ReservationRequestId { get; }
    public Guid TenantId { get; }
    public Guid WarehouseId { get; }
    public Guid VariantId { get; }
    public decimal Quantity { get; }
    public StockReservationStatus Status { get; private set; } = StockReservationStatus.Reserved;
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; private set; }
    public DateTimeOffset? ReleasedAt { get; private set; }
    public DateTimeOffset? FulfilledAt { get; private set; }

    public static StockReservation Create(
        Guid reservationRequestId,
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        decimal quantity,
        DateTimeOffset? createdAt = null)
    {
        ValidateIdentity(reservationRequestId, nameof(reservationRequestId));
        ValidateIdentity(tenantId, nameof(tenantId));
        ValidateIdentity(warehouseId, nameof(warehouseId));
        ValidateIdentity(variantId, nameof(variantId));

        if (quantity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(quantity), "Reservation quantity must be greater than zero.");
        }
        InventoryQuantity.Validate(quantity, nameof(quantity));

        var timestamp = (createdAt ?? DateTimeOffset.UtcNow).ToUniversalTime();
        return new StockReservation(
            Guid.NewGuid(),
            reservationRequestId,
            tenantId,
            warehouseId,
            variantId,
            quantity,
            timestamp);
    }

    public void Release(DateTimeOffset? releasedAt = null)
    {
        EnsureReserved();
        var timestamp = ValidateTransitionTimestamp(releasedAt);

        Status = StockReservationStatus.Released;
        ReleasedAt = timestamp;
        UpdatedAt = timestamp;
    }

    public void Fulfill(DateTimeOffset? fulfilledAt = null)
    {
        EnsureReserved();
        var timestamp = ValidateTransitionTimestamp(fulfilledAt);

        Status = StockReservationStatus.Fulfilled;
        FulfilledAt = timestamp;
        UpdatedAt = timestamp;
    }

    private DateTimeOffset ValidateTransitionTimestamp(DateTimeOffset? timestamp)
    {
        var transitionAt = (timestamp ?? DateTimeOffset.UtcNow).ToUniversalTime();
        if (transitionAt < CreatedAt)
        {
            throw new ArgumentOutOfRangeException(nameof(timestamp), "Transition time cannot precede reservation creation.");
        }

        return transitionAt;
    }

    private void EnsureReserved()
    {
        if (Status != StockReservationStatus.Reserved)
        {
            throw new InvalidOperationException($"A {Status} reservation cannot be changed.");
        }
    }

    private static void ValidateIdentity(Guid id, string parameterName)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Identity cannot be empty.", parameterName);
        }
    }
}
