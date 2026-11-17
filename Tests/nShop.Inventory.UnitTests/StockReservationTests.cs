using nShop.Inventory.Domain;

namespace nShop.Inventory.UnitTests;

public class StockReservationTests
{
    [Fact]
    public void Create_StoresReservationIdentityAndStartsReserved()
    {
        var requestId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var createdAt = new DateTimeOffset(2026, 1, 1, 10, 0, 0, TimeSpan.FromHours(2));

        var reservation = StockReservation.Create(
            requestId,
            tenantId,
            warehouseId,
            variantId,
            3,
            createdAt);

        Assert.NotEqual(Guid.Empty, reservation.Id);
        Assert.Equal(requestId, reservation.ReservationRequestId);
        Assert.Equal(tenantId, reservation.TenantId);
        Assert.Equal(warehouseId, reservation.WarehouseId);
        Assert.Equal(variantId, reservation.VariantId);
        Assert.Equal(3, reservation.Quantity);
        Assert.Equal(StockReservationStatus.Reserved, reservation.Status);
        Assert.Equal(createdAt.ToUniversalTime(), reservation.CreatedAt);
        Assert.Equal(reservation.CreatedAt, reservation.UpdatedAt);
        Assert.Null(reservation.ReleasedAt);
        Assert.Null(reservation.FulfilledAt);
    }

    [Fact]
    public void Create_RejectsInvalidRequestIdentityAndQuantity()
    {
        Assert.Throws<ArgumentException>(() =>
            StockReservation.Create(Guid.Empty, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            StockReservation.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            StockReservation.Create(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), -1));
    }

    [Fact]
    public void Release_TransitionsReservationAndRecordsTimestamp()
    {
        var createdAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var releasedAt = createdAt.AddMinutes(5);
        var reservation = CreateReservation(createdAt);

        reservation.Release(releasedAt);

        Assert.Equal(StockReservationStatus.Released, reservation.Status);
        Assert.Equal(releasedAt, reservation.ReleasedAt);
        Assert.Equal(releasedAt, reservation.UpdatedAt);
        Assert.Null(reservation.FulfilledAt);
    }

    [Fact]
    public void Fulfill_TransitionsReservationAndRecordsTimestamp()
    {
        var createdAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var fulfilledAt = createdAt.AddMinutes(5);
        var reservation = CreateReservation(createdAt);

        reservation.Fulfill(fulfilledAt);

        Assert.Equal(StockReservationStatus.Fulfilled, reservation.Status);
        Assert.Equal(fulfilledAt, reservation.FulfilledAt);
        Assert.Equal(fulfilledAt, reservation.UpdatedAt);
        Assert.Null(reservation.ReleasedAt);
    }

    [Fact]
    public void ReleasedReservation_CannotBeFulfilledOrReleasedAgain()
    {
        var reservation = CreateReservation();
        reservation.Release();

        Assert.Throws<InvalidOperationException>(() => reservation.Release());
        Assert.Throws<InvalidOperationException>(() => reservation.Fulfill());
    }

    [Fact]
    public void FulfilledReservation_CannotBeReleasedOrFulfilledAgain()
    {
        var reservation = CreateReservation();
        reservation.Fulfill();

        Assert.Throws<InvalidOperationException>(() => reservation.Release());
        Assert.Throws<InvalidOperationException>(() => reservation.Fulfill());
    }

    [Fact]
    public void Transition_CannotPrecedeCreationAndDoesNotMutateState()
    {
        var createdAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var reservation = CreateReservation(createdAt);

        Assert.Throws<ArgumentOutOfRangeException>(() => reservation.Release(createdAt.AddTicks(-1)));

        Assert.Equal(StockReservationStatus.Reserved, reservation.Status);
        Assert.Null(reservation.ReleasedAt);
        Assert.Equal(createdAt, reservation.UpdatedAt);
    }

    private static StockReservation CreateReservation(DateTimeOffset? createdAt = null) =>
        StockReservation.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            2,
            createdAt ?? DateTimeOffset.UtcNow);
}
