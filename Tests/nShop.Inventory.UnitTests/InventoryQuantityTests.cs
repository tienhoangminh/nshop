using nShop.Inventory.Domain;

namespace nShop.Inventory.UnitTests;

public class InventoryQuantityTests
{
    [Fact]
    public void IsValid_AcceptsValuesRepresentableAtScaleThree()
    {
        Assert.All(
            new[] { 0m, 10m, 10.1m, 10.123m, 10.1230m, InventoryQuantity.Maximum },
            quantity => Assert.True(InventoryQuantity.IsValid(quantity)));
    }

    [Fact]
    public void IsValid_RejectsExcessPrecisionAndOutOfRangeValues()
    {
        Assert.All(
            new[] { 10.1234m, 0.0001m, 1000000000000000m, -1000000000000000m },
            quantity => Assert.False(InventoryQuantity.IsValid(quantity)));
    }

    [Fact]
    public void DomainQuantityEntryPoints_RejectInvalidPrecisionAndRange()
    {
        var balance = StockBalance.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1);

        foreach (var quantity in new[] { 10.1234m, 0.0001m, 1000000000000000m })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => StockBalance.Create(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), quantity));
            Assert.Throws<ArgumentOutOfRangeException>(() => balance.Receive(quantity));
            Assert.Throws<ArgumentOutOfRangeException>(() => balance.Reserve(quantity));
            Assert.Throws<ArgumentOutOfRangeException>(() => balance.Adjust(quantity));
            Assert.Throws<ArgumentOutOfRangeException>(() => balance.ReceiveReturn(quantity));
            Assert.Throws<ArgumentOutOfRangeException>(() => balance.TransferIn(quantity));
            Assert.Throws<ArgumentOutOfRangeException>(() => balance.TransferOut(quantity));
            Assert.Throws<ArgumentOutOfRangeException>(() => StockReservation.Create(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), quantity));
            Assert.Throws<ArgumentOutOfRangeException>(() => StockMovement.Create(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), StockMovementType.Adjustment, quantity, Guid.NewGuid()));
        }
    }

    [Fact]
    public void BalanceMutations_RejectResultsOutsideNumericColumnRange()
    {
        var balance = StockBalance.Create(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), InventoryQuantity.Maximum);

        Assert.Throws<ArgumentOutOfRangeException>(() => balance.Receive(0.001m));
        Assert.Equal(InventoryQuantity.Maximum, balance.OnHandQuantity);
    }
}
