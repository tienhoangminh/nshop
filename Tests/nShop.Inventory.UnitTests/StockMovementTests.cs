using nShop.Inventory.Domain;

namespace nShop.Inventory.UnitTests;

public class StockMovementTests
{
    [Fact]
    public void Create_StoresMovementAndNormalizesTimestamp()
    {
        var occurredAt = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.FromHours(2));
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var referenceId = Guid.NewGuid();

        var movement = StockMovement.Create(
            tenantId,
            warehouseId,
            variantId,
            StockMovementType.Receipt,
            4,
            referenceId,
            occurredAt);

        Assert.NotEqual(Guid.Empty, movement.Id);
        Assert.Equal(tenantId, movement.TenantId);
        Assert.Equal(warehouseId, movement.WarehouseId);
        Assert.Equal(variantId, movement.VariantId);
        Assert.Equal(StockMovementType.Receipt, movement.Type);
        Assert.Equal(4, movement.QuantityChange);
        Assert.Equal(referenceId, movement.ReferenceId);
        Assert.Equal(occurredAt.ToUniversalTime(), movement.OccurredAt);
    }

    [Fact]
    public void Create_RejectsEmptyIdentityAndUnknownMovementType()
    {
        Assert.Throws<ArgumentException>(() =>
            StockMovement.Create(Guid.Empty, Guid.NewGuid(), Guid.NewGuid(), StockMovementType.Receipt, 1, Guid.NewGuid()));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            StockMovement.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), (StockMovementType)999, 1, Guid.NewGuid()));
    }

    [Fact]
    public void Create_RejectsZeroQuantityChange()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            StockMovement.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                StockMovementType.Adjustment,
                0,
                Guid.NewGuid()));
    }

    [Fact]
    public void Create_RejectsEmptyReferenceId()
    {
        Assert.Throws<ArgumentException>(() =>
            StockMovement.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                StockMovementType.Receipt,
                1,
                Guid.Empty));
    }

    [Theory]
    [InlineData(StockMovementType.Receipt, -1)]
    [InlineData(StockMovementType.TransferIn, -1)]
    [InlineData(StockMovementType.Return, -1)]
    [InlineData(StockMovementType.Dispatch, 1)]
    [InlineData(StockMovementType.TransferOut, 1)]
    public void Create_RejectsQuantityDirectionThatConflictsWithMovementType(
        StockMovementType type,
        decimal quantityChange)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            StockMovement.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                type,
                quantityChange,
                Guid.NewGuid()));
    }

    [Theory]
    [InlineData(StockMovementType.Adjustment, 2)]
    [InlineData(StockMovementType.Adjustment, -2)]
    [InlineData(StockMovementType.Dispatch, -2)]
    public void Create_AllowsValidSignedQuantityChange(StockMovementType type, decimal quantityChange)
    {
        var movement = StockMovement.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            type,
            quantityChange,
            Guid.NewGuid());

        Assert.Equal(type, movement.Type);
        Assert.Equal(quantityChange, movement.QuantityChange);
    }
}
