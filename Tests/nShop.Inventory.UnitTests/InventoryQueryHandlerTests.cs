using nShop.Inventory.Application.Handlers;
using nShop.Inventory.Application.Outcomes;
using nShop.Inventory.Application.Queries;
using nShop.Inventory.Domain;

namespace nShop.Inventory.UnitTests;

public class InventoryQueryHandlerTests
{
    [Fact]
    public async Task GetStockBalance_UsesTenantFromTrustedContext()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var context = new InventoryApplicationTestContext(tenantId);
        var balance = StockBalance.Create(tenantId, warehouseId, variantId, 5);
        context.Balances.Seed(balance);
        var handler = new GetStockBalanceQueryHandler(context, context.Balances);

        var result = await handler.Handle(
            new GetStockBalanceQuery(warehouseId, variantId),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Same(balance, result.Value);
    }

    [Fact]
    public async Task GetStockBalance_ReturnsNotFoundForDifferentTenant()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var context = new InventoryApplicationTestContext(tenantId);
        context.Balances.Seed(StockBalance.Create(
            Guid.NewGuid(),
            warehouseId,
            variantId,
            5));
        var handler = new GetStockBalanceQueryHandler(context, context.Balances);

        var result = await handler.Handle(
            new GetStockBalanceQuery(warehouseId, variantId),
            CancellationToken.None);

        Assert.Equal(InventoryError.StockNotFound, result.Error);
    }

    [Fact]
    public async Task GetStockReservation_ReturnsNotFoundWhenMissing()
    {
        var context = new InventoryApplicationTestContext(Guid.NewGuid());
        var handler = new GetStockReservationQueryHandler(context, context.Reservations);

        var result = await handler.Handle(
            new GetStockReservationQuery(Guid.NewGuid()),
            CancellationToken.None);

        Assert.Equal(InventoryError.ReservationNotFound, result.Error);
    }

    [Fact]
    public async Task GetStockReservation_DoesNotReturnAnotherTenantsReservation()
    {
        var tenantId = Guid.NewGuid();
        var context = new InventoryApplicationTestContext(tenantId);
        var reservation = StockReservation.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            1);
        context.Reservations.Seed(reservation);
        var handler = new GetStockReservationQueryHandler(context, context.Reservations);

        var result = await handler.Handle(
            new GetStockReservationQuery(reservation.Id),
            CancellationToken.None);

        Assert.Equal(InventoryError.ReservationNotFound, result.Error);
    }
}
