using nShop.Inventory.Application.Commands;
using nShop.Inventory.Application.Handlers;
using nShop.Inventory.Application.Outcomes;
using nShop.Inventory.Domain;

namespace nShop.Inventory.UnitTests;

public class InventoryCommandHandlerTests
{
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _warehouseId = Guid.NewGuid();
    private readonly Guid _variantId = Guid.NewGuid();

    [Fact]
    public async Task ReceiveStock_UsesTrustedTenantAndPersistsBalanceAndMovement()
    {
        var context = CreateContext();
        var handler = new ReceiveStockCommandHandler(
            context, context.Balances, context.Movements, context.Outbox,
            context.OperationRequests, context.UnitOfWork);

        var result = await handler.Handle(
            new ReceiveStockCommand(_warehouseId, _variantId, 5, Guid.NewGuid()),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(_tenantId, result.Value!.TenantId);
        Assert.Equal(5, result.Value.OnHandQuantity);
        Assert.Single(context.Movements.Items);
        Assert.Equal(StockMovementType.Receipt, context.Movements.Items[0].Type);
        Assert.Single(context.Outbox.Items);
        Assert.Equal(1, context.UnitOfWork.SaveCount);
    }

    [Fact]
    public async Task ReceiveStock_RepeatedKeyReturnsStoredResultWithoutRepeatingMovement()
    {
        var context = CreateContext();
        var handler = new ReceiveStockCommandHandler(
            context, context.Balances, context.Movements, context.Outbox,
            context.OperationRequests, context.UnitOfWork);
        var command = new ReceiveStockCommand(_warehouseId, _variantId, 5, Guid.NewGuid());

        var first = await handler.Handle(command, CancellationToken.None);
        var retry = await handler.Handle(command, CancellationToken.None);

        Assert.True(first.IsSuccess);
        Assert.True(retry.IsSuccess);
        Assert.Equal(5, retry.Value!.OnHandQuantity);
        Assert.Single(context.Movements.Items);
        Assert.Equal(1, context.OperationRequests.Count);
    }

    [Fact]
    public async Task ReceiveStock_RejectsMissingTenantWithoutPersisting()
    {
        var context = CreateContext(Guid.Empty);
        var handler = new ReceiveStockCommandHandler(
            context, context.Balances, context.Movements, context.Outbox,
            context.OperationRequests, context.UnitOfWork);

        var result = await handler.Handle(
            new ReceiveStockCommand(_warehouseId, _variantId, 5, Guid.NewGuid()),
            CancellationToken.None);

        Assert.Equal(InventoryError.InvalidTenantContext, result.Error);
        Assert.Empty(context.Movements.Items);
        Assert.Equal(0, context.UnitOfWork.SaveCount);
    }

    [Fact]
    public async Task ReceiveStock_RejectsEmptyIdempotencyKey()
    {
        var context = CreateContext();
        var handler = new ReceiveStockCommandHandler(
            context, context.Balances, context.Movements, context.Outbox,
            context.OperationRequests, context.UnitOfWork);

        var result = await handler.Handle(
            new ReceiveStockCommand(_warehouseId, _variantId, 5, Guid.Empty),
            CancellationToken.None);

        Assert.Equal(InventoryError.InvalidIdempotencyKey, result.Error);
        Assert.Empty(context.Movements.Items);
        Assert.Equal(0, context.UnitOfWork.SaveCount);
    }

    [Fact]
    public async Task ReserveStock_ReturnsStockNotFoundWhenBalanceDoesNotExist()
    {
        var context = CreateContext();
        var handler = new ReserveStockCommandHandler(
            context,
            context.Balances,
            context.Reservations,
            context.Outbox,
            context.UnitOfWork);

        var result = await handler.Handle(
            NewReserveCommand(),
            CancellationToken.None);

        Assert.Equal(InventoryError.StockNotFound, result.Error);
        Assert.Equal(0, context.UnitOfWork.SaveCount);
    }

    [Fact]
    public async Task ReserveStock_RejectsNonPositiveQuantity()
    {
        var context = CreateContext();
        var handler = new ReserveStockCommandHandler(
            context,
            context.Balances,
            context.Reservations,
            context.Outbox,
            context.UnitOfWork);

        var result = await handler.Handle(
            NewReserveCommand(quantity: 0),
            CancellationToken.None);

        Assert.Equal(InventoryError.InvalidQuantity, result.Error);
        Assert.Equal(0, context.UnitOfWork.SaveCount);
    }

    [Fact]
    public async Task ReserveStock_RejectsEmptyRequestId()
    {
        var context = CreateContext();
        var handler = new ReserveStockCommandHandler(
            context,
            context.Balances,
            context.Reservations,
            context.Outbox,
            context.UnitOfWork);

        var result = await handler.Handle(
            NewReserveCommand(Guid.Empty),
            CancellationToken.None);

        Assert.Equal(InventoryError.InvalidReservationRequestId, result.Error);
        Assert.Equal(0, context.UnitOfWork.SaveCount);
    }

    [Fact]
    public async Task ReserveStock_ReturnsInsufficientQuantityWithoutChangingBalance()
    {
        var context = CreateContext();
        var balance = SeedBalance(context, 4);
        var handler = new ReserveStockCommandHandler(
            context,
            context.Balances,
            context.Reservations,
            context.Outbox,
            context.UnitOfWork);

        var result = await handler.Handle(
            NewReserveCommand(quantity: 5),
            CancellationToken.None);

        Assert.Equal(InventoryError.InsufficientAvailableQuantity, result.Error);
        Assert.Equal(0, balance.ReservedQuantity);
        Assert.Equal(0, context.UnitOfWork.SaveCount);
    }

    [Fact]
    public async Task ReserveStock_ReturnsPreviouslyCreatedReservationForSameRequest()
    {
        var context = CreateContext();
        SeedBalance(context, 5);
        var requestId = Guid.NewGuid();
        var existing = StockReservation.Create(
            requestId,
            _tenantId,
            _warehouseId,
            _variantId,
            1);
        context.Reservations.Seed(existing);
        var handler = new ReserveStockCommandHandler(
            context,
            context.Balances,
            context.Reservations,
            context.Outbox,
            context.UnitOfWork);

        var result = await handler.Handle(
            NewReserveCommand(requestId),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(existing.Id, result.Value!.Id);
        Assert.Equal(0, context.UnitOfWork.SaveCount);
    }

    [Fact]
    public async Task ReserveStock_ReturnsConflictWhenRequestIdIsReusedWithDifferentPayload()
    {
        var context = CreateContext();
        SeedBalance(context, 5);
        var requestId = Guid.NewGuid();
        context.Reservations.Seed(StockReservation.Create(
            requestId,
            _tenantId,
            _warehouseId,
            _variantId,
            1));
        var handler = new ReserveStockCommandHandler(
            context,
            context.Balances,
            context.Reservations,
            context.Outbox,
            context.UnitOfWork);

        var result = await handler.Handle(
            NewReserveCommand(requestId, quantity: 2),
            CancellationToken.None);

        Assert.Equal(InventoryError.IdempotencyConflict, result.Error);
        Assert.Equal(0, context.UnitOfWork.SaveCount);
    }

    [Fact]
    public async Task ReserveStock_ReservesBalanceAndCreatesReservationAtomically()
    {
        var context = CreateContext();
        var balance = SeedBalance(context, 5);
        var handler = new ReserveStockCommandHandler(
            context,
            context.Balances,
            context.Reservations,
            context.Outbox,
            context.UnitOfWork);

        var result = await handler.Handle(
            NewReserveCommand(quantity: 3),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(_tenantId, result.Value!.TenantId);
        Assert.Equal(3, balance.ReservedQuantity);
        Assert.Equal(2, balance.AvailableQuantity);
        Assert.Equal(StockReservationStatus.Reserved, result.Value.Status);
        Assert.Equal(1, context.UnitOfWork.SaveCount);
    }

    [Fact]
    public async Task ReleaseReservation_UpdatesBalanceAndReservation()
    {
        var context = CreateContext();
        var balance = SeedBalance(context, 6);
        balance.Reserve(2);
        var reservation = SeedReservation(context, 2);
        var handler = new ReleaseStockReservationCommandHandler(
            context,
            context.Balances,
            context.Reservations,
            context.Outbox,
            context.UnitOfWork);

        var result = await handler.Handle(
            new ReleaseStockReservationCommand(reservation.Id),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(StockReservationStatus.Released, reservation.Status);
        Assert.Equal(0, balance.ReservedQuantity);
        Assert.Empty(context.Movements.Items);
        Assert.Equal(1, context.UnitOfWork.SaveCount);
    }

    [Fact]
    public async Task ReleaseReservation_ReturnsReservationNotFound()
    {
        var context = CreateContext();
        var handler = new ReleaseStockReservationCommandHandler(
            context,
            context.Balances,
            context.Reservations,
            context.Outbox,
            context.UnitOfWork);

        var result = await handler.Handle(
            new ReleaseStockReservationCommand(Guid.NewGuid()),
            CancellationToken.None);

        Assert.Equal(InventoryError.ReservationNotFound, result.Error);
        Assert.Equal(0, context.UnitOfWork.SaveCount);
    }

    [Fact]
    public async Task ReleaseReservation_ReturnsInvalidStateWithoutChangingBalance()
    {
        var context = CreateContext();
        var balance = SeedBalance(context, 6);
        balance.Reserve(2);
        var reservation = SeedReservation(context, 2);
        reservation.Fulfill();
        var handler = new ReleaseStockReservationCommandHandler(
            context,
            context.Balances,
            context.Reservations,
            context.Outbox,
            context.UnitOfWork);

        var result = await handler.Handle(
            new ReleaseStockReservationCommand(reservation.Id),
            CancellationToken.None);

        Assert.Equal(InventoryError.InvalidReservationState, result.Error);
        Assert.Equal(2, balance.ReservedQuantity);
        Assert.Equal(0, context.UnitOfWork.SaveCount);
    }

    [Fact]
    public async Task FulfillReservation_UpdatesBalanceReservationAndDispatchMovement()
    {
        var context = CreateContext();
        var balance = SeedBalance(context, 6);
        balance.Reserve(2);
        var reservation = SeedReservation(context, 2);
        var handler = new FulfillStockReservationCommandHandler(
            context,
            context.Balances,
            context.Movements,
            context.Reservations,
            context.Outbox,
            context.UnitOfWork);

        var result = await handler.Handle(
            new FulfillStockReservationCommand(reservation.Id),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(StockReservationStatus.Fulfilled, reservation.Status);
        Assert.Equal(4, balance.OnHandQuantity);
        Assert.Equal(0, balance.ReservedQuantity);
        var movement = Assert.Single(context.Movements.Items);
        Assert.Equal(StockMovementType.Dispatch, movement.Type);
        Assert.Equal(-2, movement.QuantityChange);
        Assert.Equal(1, context.UnitOfWork.SaveCount);
    }

    [Fact]
    public async Task AdjustStock_ReturnsInsufficientQuantityWhenAdjustmentConsumesReservedStock()
    {
        var context = CreateContext();
        var balance = SeedBalance(context, 5);
        balance.Reserve(2);
        var handler = new AdjustStockCommandHandler(
            context,
            context.Balances,
            context.Movements,
            context.OperationRequests,
            context.UnitOfWork);

        var result = await handler.Handle(
            new AdjustStockCommand(_warehouseId, _variantId, -4, Guid.NewGuid()),
            CancellationToken.None);

        Assert.Equal(InventoryError.InsufficientAvailableQuantity, result.Error);
        Assert.Equal(5, balance.OnHandQuantity);
        Assert.Empty(context.Movements.Items);
        Assert.Equal(0, context.UnitOfWork.SaveCount);
    }

    [Fact]
    public async Task AdjustStock_RejectsZeroQuantityChange()
    {
        var context = CreateContext();
        var handler = new AdjustStockCommandHandler(
            context,
            context.Balances,
            context.Movements,
            context.OperationRequests,
            context.UnitOfWork);

        var result = await handler.Handle(
            new AdjustStockCommand(_warehouseId, _variantId, 0, Guid.NewGuid()),
            CancellationToken.None);

        Assert.Equal(InventoryError.InvalidQuantity, result.Error);
        Assert.Equal(0, context.UnitOfWork.SaveCount);
    }

    private InventoryApplicationTestContext CreateContext(Guid? tenantId = null) =>
        new(tenantId ?? _tenantId);

    private StockBalance SeedBalance(InventoryApplicationTestContext context, decimal onHand)
    {
        var balance = StockBalance.Create(_tenantId, _warehouseId, _variantId, onHand);
        context.Balances.Seed(balance);
        return balance;
    }

    private StockReservation SeedReservation(InventoryApplicationTestContext context, decimal quantity)
    {
        var reservation = StockReservation.Create(
            Guid.NewGuid(),
            _tenantId,
            _warehouseId,
            _variantId,
            quantity);
        context.Reservations.Seed(reservation);
        return reservation;
    }

    private ReserveStockCommand NewReserveCommand(Guid? requestId = null, decimal quantity = 1) =>
        new(requestId ?? Guid.NewGuid(), _warehouseId, _variantId, quantity);
}
