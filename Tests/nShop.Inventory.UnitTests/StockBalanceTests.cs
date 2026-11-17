using nShop.Inventory.Domain;

namespace nShop.Inventory.UnitTests;

public class StockBalanceTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid WarehouseId = Guid.NewGuid();
    private static readonly Guid VariantId = Guid.NewGuid();

    [Fact]
    public void Create_InitializesQuantitiesAndDerivesAvailableQuantity()
    {
        var balance = StockBalance.Create(TenantId, WarehouseId, VariantId, 10);

        Assert.Equal(10, balance.OnHandQuantity);
        Assert.Equal(0, balance.ReservedQuantity);
        Assert.Equal(10, balance.AvailableQuantity);
    }

    [Theory]
    [InlineData(-1)]
    public void Create_RejectsNegativeOnHandQuantity(decimal quantity)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            StockBalance.Create(TenantId, WarehouseId, VariantId, quantity));
    }

    [Fact]
    public void Create_RejectsEmptyIdentity()
    {
        Assert.Throws<ArgumentException>(() =>
            StockBalance.Create(Guid.Empty, WarehouseId, VariantId));
    }

    [Fact]
    public void ReserveAndRelease_KeepAvailableQuantityConsistent()
    {
        var balance = StockBalance.Create(TenantId, WarehouseId, VariantId, 10);

        balance.Reserve(4);
        Assert.Equal(4, balance.ReservedQuantity);
        Assert.Equal(6, balance.AvailableQuantity);

        balance.ReleaseReservation(1);
        Assert.Equal(3, balance.ReservedQuantity);
        Assert.Equal(7, balance.AvailableQuantity);
    }

    [Fact]
    public void Reserve_RejectsZeroNegativeAndUnavailableQuantity()
    {
        var balance = StockBalance.Create(TenantId, WarehouseId, VariantId, 5);

        Assert.Throws<ArgumentOutOfRangeException>(() => balance.Reserve(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => balance.Reserve(-1));
        Assert.Throws<InvalidOperationException>(() => balance.Reserve(6));

        Assert.Equal(0, balance.ReservedQuantity);
        Assert.Equal(5, balance.AvailableQuantity);
    }

    [Fact]
    public void ReleaseAndFulfill_RejectAmountsAboveReserved()
    {
        var balance = StockBalance.Create(TenantId, WarehouseId, VariantId, 5);

        Assert.Throws<InvalidOperationException>(() => balance.ReleaseReservation(1));
        Assert.Throws<InvalidOperationException>(() => balance.FulfillReservation(1));
        Assert.Equal(5, balance.OnHandQuantity);
    }

    [Fact]
    public void FulfillReservation_ReducesOnHandAndReservedAndReturnsDispatchMovement()
    {
        var balance = StockBalance.Create(TenantId, WarehouseId, VariantId, 10);
        balance.Reserve(4);

        var movement = balance.FulfillReservation(3);

        Assert.Equal(7, balance.OnHandQuantity);
        Assert.Equal(1, balance.ReservedQuantity);
        Assert.Equal(6, balance.AvailableQuantity);
        Assert.Equal(StockMovementType.Dispatch, movement.Type);
        Assert.Equal(-3, movement.QuantityChange);
    }

    [Fact]
    public void TransferOut_CannotReduceStockBelowReservations()
    {
        var balance = StockBalance.Create(TenantId, WarehouseId, VariantId, 5);
        balance.Reserve(3);

        Assert.Throws<InvalidOperationException>(() => balance.TransferOut(3));

        Assert.Equal(5, balance.OnHandQuantity);
        Assert.Equal(3, balance.ReservedQuantity);
    }

    [Fact]
    public void ReceiptAdjustmentTransferAndReturn_ApplyQuantityChanges()
    {
        var balance = StockBalance.Create(TenantId, WarehouseId, VariantId, 5);

        var receipt = balance.Receive(2);
        var transferIn = balance.TransferIn(1);
        var returned = balance.ReceiveReturn(3);
        var adjustment = balance.Adjust(-2);
        var transferOut = balance.TransferOut(1);

        Assert.Equal(8, balance.OnHandQuantity);
        Assert.Equal(8, balance.AvailableQuantity);
        Assert.Equal(StockMovementType.Receipt, receipt.Type);
        Assert.Equal(2, receipt.QuantityChange);
        Assert.Equal(StockMovementType.TransferIn, transferIn.Type);
        Assert.Equal(1, transferIn.QuantityChange);
        Assert.Equal(StockMovementType.Return, returned.Type);
        Assert.Equal(3, returned.QuantityChange);
        Assert.Equal(StockMovementType.Adjustment, adjustment.Type);
        Assert.Equal(-2, adjustment.QuantityChange);
        Assert.Equal(StockMovementType.TransferOut, transferOut.Type);
        Assert.Equal(-1, transferOut.QuantityChange);
    }

    [Fact]
    public void Adjustment_CannotMakeOnHandNegativeOrConsumeReservedStock()
    {
        var balance = StockBalance.Create(TenantId, WarehouseId, VariantId, 4);
        balance.Reserve(2);

        Assert.Throws<InvalidOperationException>(() => balance.Adjust(-3));
        Assert.Throws<InvalidOperationException>(() => balance.Adjust(-5));

        Assert.Equal(4, balance.OnHandQuantity);
        Assert.Equal(2, balance.ReservedQuantity);
    }

    [Fact]
    public void MovementOperations_RejectNonPositiveQuantities()
    {
        var balance = StockBalance.Create(TenantId, WarehouseId, VariantId, 5);

        Assert.Throws<ArgumentOutOfRangeException>(() => balance.Receive(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => balance.TransferOut(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => balance.Adjust(0));
    }

    [Fact]
    public void TransferInAndOutMovementsShareOperationReference()
    {
        var source = StockBalance.Create(TenantId, WarehouseId, VariantId, 8);
        var destination = StockBalance.Create(TenantId, Guid.NewGuid(), VariantId);
        var transferId = Guid.NewGuid();

        var outbound = source.TransferOut(3, transferId);
        var inbound = destination.TransferIn(3, transferId);

        Assert.Equal(5, source.OnHandQuantity);
        Assert.Equal(3, destination.OnHandQuantity);
        Assert.Equal(StockMovementType.TransferOut, outbound.Type);
        Assert.Equal(StockMovementType.TransferIn, inbound.Type);
        Assert.Equal(-3, outbound.QuantityChange);
        Assert.Equal(3, inbound.QuantityChange);
        Assert.Equal(transferId, outbound.ReferenceId);
        Assert.Equal(transferId, inbound.ReferenceId);
    }
}
