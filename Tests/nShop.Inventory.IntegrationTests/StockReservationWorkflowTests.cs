using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Application.Commands;
using nShop.Inventory.Application.Handlers;
using nShop.Inventory.Application.IntegrationEvents;
using nShop.Inventory.Application.Outcomes;
using nShop.Inventory.Domain;
using nShop.Inventory.Infrastructure.Persistence;
using nShop.Inventory.Infrastructure.Persistence.Repositories;

namespace nShop.Inventory.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class StockReservationWorkflowTests(PostgreSqlFixture fixture)
{
    [Fact]
    public async Task ReserveStock_CommitsBalanceAndReservationTogether()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 5);

        var result = await ReserveStock(
            tenantId,
            new ReserveStockCommand(Guid.NewGuid(), warehouseId, variantId, 3));

        Assert.True(result.IsSuccess);
        Assert.Equal(StockReservationStatus.Reserved, result.Value!.Status);
        await AssertInventoryState(tenantId, warehouseId, variantId, onHand: 5, reserved: 3, reservations: 1);
        await AssertOutboxTenantAsync<StockReservedIntegrationEvent>(tenantId);
    }

    [Fact]
    public async Task ReserveStock_InsufficientStockMakesNoChanges()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 2);

        var result = await ReserveStock(
            tenantId,
            new ReserveStockCommand(Guid.NewGuid(), warehouseId, variantId, 3));

        Assert.Equal(InventoryError.InsufficientAvailableQuantity, result.Error);
        await AssertInventoryState(tenantId, warehouseId, variantId, onHand: 2, reserved: 0, reservations: 0);
    }

    [Fact]
    public async Task ConcurrentReservationsCannotOversellAvailableStock()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 5);

        var firstTask = ReserveStock(
            tenantId,
            new ReserveStockCommand(Guid.NewGuid(), warehouseId, variantId, 4));
        var secondTask = ReserveStock(
            tenantId,
            new ReserveStockCommand(Guid.NewGuid(), warehouseId, variantId, 4));

        var results = await Task.WhenAll(firstTask, secondTask);

        Assert.Single(results.Where(result => result.IsSuccess));
        Assert.Single(results.Where(result => result.Error == InventoryError.InsufficientAvailableQuantity));
        await AssertInventoryState(tenantId, warehouseId, variantId, onHand: 5, reserved: 4, reservations: 1);
    }

    [Fact]
    public async Task ConcurrentReleasesOfOneReservationReleaseExactlyOnce()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 5);
        var reserved = await ReserveStock(
            tenantId,
            new ReserveStockCommand(Guid.NewGuid(), warehouseId, variantId, 3));

        var results = await RunConcurrently(
            () => UpdateReservation(tenantId, reserved.Value!.Id, fulfill: false),
            () => UpdateReservation(tenantId, reserved.Value!.Id, fulfill: false));

        Assert.Single(new[] { results.First, results.Second }.Where(result => result.IsSuccess));
        Assert.Single(new[] { results.First, results.Second }
            .Where(result => result.Error == InventoryError.InvalidReservationState));
        await AssertInventoryState(tenantId, warehouseId, variantId, onHand: 5, reserved: 0, reservations: 1);
        Assert.Equal(0, await CountTenantMovements(tenantId));
        Assert.Equal(1, await CountOutboxEventsAsync<StockReservedIntegrationEvent>(tenantId));
        Assert.Equal(1, await CountOutboxEventsAsync<StockReservationReleasedIntegrationEvent>(tenantId));
        Assert.Equal(0, await CountOutboxEventsAsync<StockReservationFulfilledIntegrationEvent>(tenantId));
        await AssertReservationStatus(tenantId, reserved.Value!.Id, StockReservationStatus.Released);
    }

    [Fact]
    public async Task ConcurrentFulfillmentsOfOneReservationFulfillExactlyOnce()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 5);
        var reserved = await ReserveStock(
            tenantId,
            new ReserveStockCommand(Guid.NewGuid(), warehouseId, variantId, 3));

        var results = await RunConcurrently(
            () => UpdateReservation(tenantId, reserved.Value!.Id, fulfill: true),
            () => UpdateReservation(tenantId, reserved.Value!.Id, fulfill: true));

        Assert.Single(new[] { results.First, results.Second }.Where(result => result.IsSuccess));
        Assert.Single(new[] { results.First, results.Second }
            .Where(result => result.Error == InventoryError.InvalidReservationState));
        await AssertInventoryState(tenantId, warehouseId, variantId, onHand: 2, reserved: 0, reservations: 1);
        Assert.Equal(1, await CountTenantMovements(tenantId));
        Assert.Equal(1, await CountOutboxEventsAsync<StockReservedIntegrationEvent>(tenantId));
        Assert.Equal(0, await CountOutboxEventsAsync<StockReservationReleasedIntegrationEvent>(tenantId));
        Assert.Equal(1, await CountOutboxEventsAsync<StockReservationFulfilledIntegrationEvent>(tenantId));
        await AssertReservationStatus(tenantId, reserved.Value!.Id, StockReservationStatus.Fulfilled);
    }

    [Fact]
    public async Task ConcurrentReleaseAndFulfillCommitOnlyOneLifecycleTransition()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 5);
        var reserved = await ReserveStock(
            tenantId,
            new ReserveStockCommand(Guid.NewGuid(), warehouseId, variantId, 3));

        var results = await RunConcurrently(
            () => UpdateReservation(tenantId, reserved.Value!.Id, fulfill: false),
            () => UpdateReservation(tenantId, reserved.Value!.Id, fulfill: true));

        Assert.Single(new[] { results.First, results.Second }.Where(result => result.IsSuccess));
        Assert.Single(new[] { results.First, results.Second }
            .Where(result => result.Error == InventoryError.InvalidReservationState));
        var released = await CountOutboxEventsAsync<StockReservationReleasedIntegrationEvent>(tenantId);
        var fulfilled = await CountOutboxEventsAsync<StockReservationFulfilledIntegrationEvent>(tenantId);
        Assert.Equal(1, released + fulfilled);
        await AssertInventoryState(
            tenantId,
            warehouseId,
            variantId,
            onHand: fulfilled == 1 ? 2 : 5,
            reserved: 0,
            reservations: 1);
        Assert.Equal(fulfilled, await CountTenantMovements(tenantId));
        await AssertReservationStatus(
            tenantId,
            reserved.Value!.Id,
            released == 1 ? StockReservationStatus.Released : StockReservationStatus.Fulfilled);
    }

    [Fact]
    public async Task ConcurrentReceiptAndReservationPreserveBothBalanceChanges()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 5);

        var receiptTask = ReceiveStock(tenantId, warehouseId, variantId, 5);
        var reservationTask = ReserveStock(
            tenantId,
            new ReserveStockCommand(Guid.NewGuid(), warehouseId, variantId, 4));

        var receipt = await receiptTask;
        var reservation = await reservationTask;

        Assert.True(receipt.IsSuccess);
        Assert.True(reservation.IsSuccess);
        await AssertInventoryState(tenantId, warehouseId, variantId, onHand: 10, reserved: 4, reservations: 1);
    }

    [Fact]
    public async Task RepeatedRequestReturnsOriginalReservationWithoutReservingTwice()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 5);
        var command = new ReserveStockCommand(requestId, warehouseId, variantId, 3);

        var first = await ReserveStock(tenantId, command);
        var retry = await ReserveStock(tenantId, command);

        Assert.True(first.IsSuccess);
        Assert.True(retry.IsSuccess);
        Assert.Equal(first.Value!.Id, retry.Value!.Id);
        await AssertInventoryState(tenantId, warehouseId, variantId, onHand: 5, reserved: 3, reservations: 1);
    }

    [Fact]
    public async Task ReusedRequestIdWithDifferentPayloadReturnsConflictWithoutChanges()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 5);

        var first = await ReserveStock(
            tenantId,
            new ReserveStockCommand(requestId, warehouseId, variantId, 2));
        var retry = await ReserveStock(
            tenantId,
            new ReserveStockCommand(requestId, warehouseId, variantId, 3));

        Assert.True(first.IsSuccess);
        Assert.Equal(InventoryError.IdempotencyConflict, retry.Error);
        await AssertInventoryState(tenantId, warehouseId, variantId, onHand: 5, reserved: 2, reservations: 1);
    }

    [Fact]
    public async Task ConcurrentRequestIdReuseWithDifferentPayloadReturnsOneConflict()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var otherWarehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 5);
        await SeedBalance(tenantId, otherWarehouseId, variantId, 5);

        var results = await Task.WhenAll(
            ReserveStock(tenantId, new ReserveStockCommand(requestId, warehouseId, variantId, 2)),
            ReserveStock(tenantId, new ReserveStockCommand(requestId, otherWarehouseId, variantId, 3)));

        Assert.Single(results.Where(result => result.IsSuccess));
        Assert.Single(results.Where(result => result.Error == InventoryError.IdempotencyConflict));
        var winner = results.Single(result => result.IsSuccess).Value!;
        await AssertInventoryState(tenantId, warehouseId, variantId, 5,
            winner.WarehouseId == warehouseId ? winner.Quantity : 0,
            winner.WarehouseId == warehouseId ? 1 : 0);
        await AssertInventoryState(tenantId, otherWarehouseId, variantId, 5,
            winner.WarehouseId == otherWarehouseId ? winner.Quantity : 0,
            winner.WarehouseId == otherWarehouseId ? 1 : 0);
    }

    [Fact]
    public async Task ConcurrentRetriesWithSameRequestIdCreateOneReservation()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 5);
        var command = new ReserveStockCommand(requestId, warehouseId, variantId, 3);

        var results = await Task.WhenAll(
            ReserveStock(tenantId, command),
            ReserveStock(tenantId, command));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Equal(results[0].Value!.Id, results[1].Value!.Id);
        await AssertInventoryState(tenantId, warehouseId, variantId, onHand: 5, reserved: 3, reservations: 1);
    }

    [Fact]
    public async Task ReleaseReservation_CommitsReservationAndBalanceTogether()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 5);
        var reserveResult = await ReserveStock(
            tenantId,
            new ReserveStockCommand(Guid.NewGuid(), warehouseId, variantId, 3));

        var result = await UpdateReservation(tenantId, reserveResult.Value!.Id, fulfill: false);

        Assert.True(result.IsSuccess);
        Assert.Equal(StockReservationStatus.Released, result.Value!.Status);
        await AssertInventoryState(tenantId, warehouseId, variantId, onHand: 5, reserved: 0, reservations: 1);
        await AssertOutboxTenantAsync<StockReservationReleasedIntegrationEvent>(tenantId);
    }

    [Fact]
    public async Task FulfillReservation_CommitsReservationBalanceAndMovementTogether()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 5);
        var reserveResult = await ReserveStock(
            tenantId,
            new ReserveStockCommand(Guid.NewGuid(), warehouseId, variantId, 3));

        var result = await UpdateReservation(tenantId, reserveResult.Value!.Id, fulfill: true);

        Assert.True(result.IsSuccess);
        Assert.Equal(StockReservationStatus.Fulfilled, result.Value!.Status);
        await using var verify = CreateDbContext(tenantId);
        var balance = await verify.StockBalances.SingleAsync();
        var movement = await verify.StockMovements.SingleAsync();
        Assert.Equal(2, balance.OnHandQuantity);
        Assert.Equal(0, balance.ReservedQuantity);
        Assert.Equal(-3, movement.QuantityChange);
        Assert.Equal(StockMovementType.Dispatch, movement.Type);
        await AssertOutboxTenantAsync<StockReservationFulfilledIntegrationEvent>(tenantId);
    }

    [Fact]
    public async Task FailedReservationInsertRollsBackBalanceUpdate()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 5);

        await using (var setup = CreateDbContext(tenantId))
        {
            await setup.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION inventory_test_fail_reservation() RETURNS trigger AS $$
                BEGIN
                    RAISE EXCEPTION 'injected reservation insert failure';
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;
                CREATE CONSTRAINT TRIGGER inventory_test_fail_reservation_insert
                AFTER INSERT ON stock_reservations
                DEFERRABLE INITIALLY DEFERRED
                FOR EACH ROW EXECUTE FUNCTION inventory_test_fail_reservation();
                """);
        }

        try
        {
            await Assert.ThrowsAsync<PostgresException>(() => ReserveStock(
                tenantId,
                new ReserveStockCommand(requestId, warehouseId, variantId, 3)));
        }
        finally
        {
            await using var cleanup = CreateDbContext(tenantId);
            await cleanup.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS inventory_test_fail_reservation_insert ON stock_reservations;
                DROP FUNCTION IF EXISTS inventory_test_fail_reservation();
                """);
        }

        await AssertInventoryState(tenantId, warehouseId, variantId, onHand: 5, reserved: 0, reservations: 0);
    }

    [Fact]
    public async Task OpposingConcurrentTransfersCompleteWithoutDeadlockAndRemainIdempotent()
    {
        var tenantId = Guid.NewGuid();
        var warehouseA = Guid.NewGuid();
        var warehouseB = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var transferAToB = new TransferStockCommand(
            warehouseA, warehouseB, variantId, 3, Guid.NewGuid(), Guid.NewGuid());
        var transferBToA = new TransferStockCommand(
            warehouseB, warehouseA, variantId, 4, Guid.NewGuid(), Guid.NewGuid());
        await SeedBalance(tenantId, warehouseA, variantId, 10);
        await SeedBalance(tenantId, warehouseB, variantId, 10);

        var results = await RunConcurrently(
            () => Transfer(tenantId, transferAToB),
            () => Transfer(tenantId, transferBToA));

        Assert.True(results.First.IsSuccess);
        Assert.True(results.Second.IsSuccess);
        await using (var verify = CreateDbContext(tenantId))
        {
            var balances = await verify.StockBalances.ToDictionaryAsync(balance => balance.WarehouseId);
            Assert.Equal(11, balances[warehouseA].OnHandQuantity);
            Assert.Equal(9, balances[warehouseB].OnHandQuantity);

            var movements = await verify.StockMovements.ToListAsync();
            Assert.Equal(4, movements.Count);
            AssertTransferPair(movements, transferAToB, warehouseA, warehouseB, -3, 3);
            AssertTransferPair(movements, transferBToA, warehouseB, warehouseA, -4, 4);
            Assert.Equal(2, await verify.InventoryOperationRequests.CountAsync());
        }

        var retry = await Transfer(tenantId, transferAToB);
        Assert.True(retry.IsSuccess);
        Assert.Equal(results.First.Value, retry.Value);
        await using var verifyRetry = CreateDbContext(tenantId);
        Assert.Equal(11, (await verifyRetry.StockBalances.SingleAsync(balance =>
            balance.WarehouseId == warehouseA)).OnHandQuantity);
        Assert.Equal(9, (await verifyRetry.StockBalances.SingleAsync(balance =>
            balance.WarehouseId == warehouseB)).OnHandQuantity);
        Assert.Equal(4, await verifyRetry.StockMovements.CountAsync());
        Assert.Equal(2, await verifyRetry.InventoryOperationRequests.CountAsync());
    }

    private async Task SeedBalance(
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        decimal onHand)
    {
        await using var dbContext = await CreateMigratedDbContext(tenantId);
        await dbContext.StockBalances.AddAsync(StockBalance.Create(tenantId, warehouseId, variantId, onHand));
        await dbContext.SaveChangesAsync();
    }

    private async Task<InventoryResult<StockReservation>> ReserveStock(
        Guid tenantId,
        ReserveStockCommand command)
    {
        await using var dbContext = CreateDbContext(tenantId);
        var handler = new ReserveStockCommandHandler(
            new TestTenantContext(tenantId),
            new StockBalanceRepository(dbContext),
            new StockReservationRepository(dbContext),
            new OutboxMessageRepository(dbContext),
            dbContext);
        return await handler.Handle(command, CancellationToken.None);
    }

    private async Task<InventoryResult<StockBalance>> ReceiveStock(
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        decimal quantity)
    {
        await using var dbContext = CreateDbContext(tenantId);
        var handler = new ReceiveStockCommandHandler(
            new TestTenantContext(tenantId),
            new StockBalanceRepository(dbContext),
            new StockMovementRepository(dbContext),
            new OutboxMessageRepository(dbContext),
            new InventoryOperationRequestRepository(dbContext),
            dbContext);
        return await handler.Handle(
            new ReceiveStockCommand(warehouseId, variantId, quantity, Guid.NewGuid()),
            CancellationToken.None);
    }

    private async Task<InventoryResult<StockReservation>> UpdateReservation(
        Guid tenantId,
        Guid reservationId,
        bool fulfill)
    {
        await using var dbContext = CreateDbContext(tenantId);
        var balances = new StockBalanceRepository(dbContext);
        var reservations = new StockReservationRepository(dbContext);

        if (fulfill)
        {
            var handler = new FulfillStockReservationCommandHandler(
                new TestTenantContext(tenantId),
                balances,
                new StockMovementRepository(dbContext),
                reservations,
                new OutboxMessageRepository(dbContext),
                dbContext);
            return await handler.Handle(new FulfillStockReservationCommand(reservationId), CancellationToken.None);
        }

        var releaseHandler = new ReleaseStockReservationCommandHandler(
            new TestTenantContext(tenantId),
            balances,
            reservations,
            new OutboxMessageRepository(dbContext),
            dbContext);
        return await releaseHandler.Handle(
            new ReleaseStockReservationCommand(reservationId),
            CancellationToken.None);
    }

    private async Task<InventoryResult<StockTransferResult>> Transfer(
        Guid tenantId,
        TransferStockCommand command)
    {
        await using var dbContext = CreateDbContext(tenantId);
        var handler = new TransferStockCommandHandler(
            new TestTenantContext(tenantId),
            new StockBalanceRepository(dbContext),
            new StockMovementRepository(dbContext),
            new InventoryOperationRequestRepository(dbContext),
            dbContext);
        return await handler.Handle(command, CancellationToken.None);
    }

    private async Task AssertInventoryState(
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        decimal onHand,
        decimal reserved,
        int reservations)
    {
        await using var verify = CreateDbContext(tenantId);
        var balance = await verify.StockBalances.SingleAsync(item =>
            item.WarehouseId == warehouseId && item.VariantId == variantId);
        Assert.Equal(onHand, balance.OnHandQuantity);
        Assert.Equal(reserved, balance.ReservedQuantity);
        Assert.Equal(onHand - reserved, balance.AvailableQuantity);
        Assert.Equal(reservations, await verify.StockReservations.CountAsync(item =>
            item.WarehouseId == warehouseId && item.VariantId == variantId));
    }

    private async Task AssertOutboxTenantAsync<TEvent>(Guid tenantId)
    {
        await using var verify = CreateDbContext(tenantId);
        var messages = await verify.OutboxMessages
            .Where(item => item.EventType == typeof(TEvent).FullName)
            .ToListAsync();
        var message = Assert.Single(messages.Where(item =>
        {
            using var candidatePayload = JsonDocument.Parse(item.Payload);
            return candidatePayload.RootElement
                .GetProperty(nameof(StockReservedIntegrationEvent.TenantId))
                .GetGuid() == tenantId;
        }));
        using var payload = JsonDocument.Parse(message.Payload);
        Assert.Equal(
            tenantId,
            payload.RootElement.GetProperty(nameof(StockReservedIntegrationEvent.TenantId)).GetGuid());
    }

    private async Task<int> CountTenantMovements(Guid tenantId)
    {
        await using var verify = CreateDbContext(tenantId);
        return await verify.StockMovements.CountAsync();
    }

    private async Task AssertReservationStatus(
        Guid tenantId,
        Guid reservationId,
        StockReservationStatus expectedStatus)
    {
        await using var verify = CreateDbContext(tenantId);
        Assert.Equal(
            expectedStatus,
            (await verify.StockReservations.SingleAsync(item => item.Id == reservationId)).Status);
    }

    private async Task<int> CountOutboxEventsAsync<TEvent>(Guid tenantId)
    {
        await using var verify = CreateDbContext(tenantId);
        var messages = await verify.OutboxMessages
            .Where(item => item.EventType == typeof(TEvent).FullName)
            .ToListAsync();
        return messages.Count(message =>
        {
            using var payload = JsonDocument.Parse(message.Payload);
            return payload.RootElement
                .GetProperty(nameof(StockReservedIntegrationEvent.TenantId))
                .GetGuid() == tenantId;
        });
    }

    private static void AssertTransferPair(
        IReadOnlyCollection<StockMovement> movements,
        TransferStockCommand command,
        Guid sourceWarehouseId,
        Guid destinationWarehouseId,
        decimal quantityOut,
        decimal quantityIn)
    {
        var pair = movements.Where(movement => movement.ReferenceId == command.TransferId).ToArray();
        Assert.Equal(2, pair.Length);
        Assert.Contains(pair, movement =>
            movement.Type == StockMovementType.TransferOut &&
            movement.WarehouseId == sourceWarehouseId &&
            movement.QuantityChange == quantityOut);
        Assert.Contains(pair, movement =>
            movement.Type == StockMovementType.TransferIn &&
            movement.WarehouseId == destinationWarehouseId &&
            movement.QuantityChange == quantityIn);
    }

    private static async Task<(T First, T Second)> RunConcurrently<T>(
        Func<Task<T>> first,
        Func<Task<T>> second)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readyCount = 0;

        async Task<T> Start(Func<Task<T>> operation)
        {
            if (Interlocked.Increment(ref readyCount) == 2)
            {
                ready.TrySetResult();
            }

            await start.Task;
            return await operation();
        }

        var firstTask = Start(first);
        var secondTask = Start(second);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        start.SetResult();
        var results = await Task.WhenAll(firstTask, secondTask).WaitAsync(TimeSpan.FromSeconds(30));
        return (results[0], results[1]);
    }

    private async Task<InventoryDbContext> CreateMigratedDbContext(Guid tenantId)
    {
        var dbContext = CreateDbContext(tenantId);
        await dbContext.Database.MigrateAsync();
        return dbContext;
    }

    private InventoryDbContext CreateDbContext(Guid tenantId) =>
        fixture.CreateDbContext(tenantId, new TestTenantContext(tenantId));

    private sealed class TestTenantContext(Guid tenantId) : IInventoryTenantContext
    {
        public Guid TenantId { get; } = tenantId;
    }
}
