using Microsoft.EntityFrameworkCore;
using System.Text.Json;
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
public sealed class StockOperationTests(PostgreSqlFixture fixture)
{
    [Fact]
    public async Task ReceiveStock_SequentialRetryReturnsOriginalResultWithoutRepeatingMutation()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var key = Guid.NewGuid();
        var referenceId = Guid.NewGuid();

        var first = await Receive(tenantId, warehouseId, variantId, 5, referenceId, key);
        await Receive(tenantId, warehouseId, variantId, 2, Guid.NewGuid());
        var retry = await Receive(tenantId, warehouseId, variantId, 5.000m, referenceId, key);

        Assert.True(first.IsSuccess);
        Assert.True(retry.IsSuccess);
        Assert.Equal(first.Value!.OnHandQuantity, retry.Value!.OnHandQuantity);
        await using var verify = await CreateContext(tenantId);
        Assert.Equal(7, (await verify.StockBalances.SingleAsync()).OnHandQuantity);
        Assert.Equal(2, await verify.StockMovements.CountAsync());
        Assert.Equal(2, await verify.InventoryOperationRequests.CountAsync());
    }

    [Fact]
    public async Task ReceiveStock_ReusedKeyWithDifferentPayloadReturnsConflictWithoutMutation()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var key = Guid.NewGuid();
        var referenceId = Guid.NewGuid();

        var first = await Receive(tenantId, warehouseId, variantId, 5, referenceId, key);
        var retry = await Receive(tenantId, warehouseId, variantId, 6, referenceId, key);

        Assert.True(first.IsSuccess);
        Assert.Equal(InventoryError.IdempotencyConflict, retry.Error);
        await using var verify = await CreateContext(tenantId);
        Assert.Equal(5, (await verify.StockBalances.SingleAsync()).OnHandQuantity);
        Assert.Single(await verify.StockMovements.ToListAsync());
        Assert.Single(await verify.InventoryOperationRequests.ToListAsync());
        var outboxMessages = await verify.OutboxMessages
            .Where(item => item.EventType == typeof(StockReceivedIntegrationEvent).FullName)
            .ToListAsync();
        Assert.Single(outboxMessages.Where(item =>
            JsonSerializer.Deserialize<StockReceivedIntegrationEvent>(item.Payload)!.TenantId == tenantId));
    }

    [Fact]
    public async Task ReceiveStock_ConcurrentIdenticalRequestsCommitOnceAndReturnSameResult()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var key = Guid.NewGuid();
        var referenceId = Guid.NewGuid();

        var results = await Task.WhenAll(
            Receive(tenantId, warehouseId, variantId, 5, referenceId, key),
            Receive(tenantId, warehouseId, variantId, 5, referenceId, key));

        Assert.All(results, result => Assert.True(result.IsSuccess));
        Assert.Equal(results[0].Value!.OnHandQuantity, results[1].Value!.OnHandQuantity);
        await using var verify = await CreateContext(tenantId);
        Assert.Equal(5, (await verify.StockBalances.SingleAsync()).OnHandQuantity);
        Assert.Single(await verify.StockMovements.ToListAsync());
        Assert.Single(await verify.InventoryOperationRequests.ToListAsync());
        var outboxMessages = await verify.OutboxMessages
            .Where(item => item.EventType == typeof(StockReceivedIntegrationEvent).FullName)
            .ToListAsync();
        Assert.Single(outboxMessages.Where(item =>
            JsonSerializer.Deserialize<StockReceivedIntegrationEvent>(item.Payload)!.TenantId == tenantId));
    }

    [Fact]
    public async Task ReceiveStock_ConcurrentDifferentPayloadsWithSameKeyHaveOneWinner()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var key = Guid.NewGuid();
        var referenceId = Guid.NewGuid();

        var results = await Task.WhenAll(
            Receive(tenantId, warehouseId, variantId, 5, referenceId, key),
            Receive(tenantId, warehouseId, variantId, 7, referenceId, key));

        Assert.Single(results.Where(result => result.IsSuccess));
        Assert.Single(results.Where(result => result.Error == InventoryError.IdempotencyConflict));
        var winnerQuantity = results.Single(result => result.IsSuccess).Value!.OnHandQuantity;
        await using var verify = await CreateContext(tenantId);
        Assert.Equal(winnerQuantity, (await verify.StockBalances.SingleAsync()).OnHandQuantity);
        Assert.Single(await verify.StockMovements.ToListAsync());
        Assert.Single(await verify.InventoryOperationRequests.ToListAsync());
    }

    [Fact]
    public async Task ReceiveStock_MovementFailureRollsBackOperationRecordAndRetryCanSucceed()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var key = Guid.NewGuid();

        await using (var setup = await CreateContext(tenantId))
        {
            await setup.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION inventory_test_fail_receipt_movement() RETURNS trigger AS $$
                BEGIN
                    IF NEW.type = 'Receipt' THEN
                        RAISE EXCEPTION 'injected receipt movement failure';
                    END IF;
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;
                CREATE TRIGGER inventory_test_fail_receipt_movement_insert
                BEFORE INSERT ON stock_movements
                FOR EACH ROW EXECUTE FUNCTION inventory_test_fail_receipt_movement();
                """);
        }

        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(() =>
                Receive(tenantId, warehouseId, variantId, 5, Guid.NewGuid(), key));
        }
        finally
        {
            await using var cleanup = await CreateContext(tenantId);
            await cleanup.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS inventory_test_fail_receipt_movement_insert ON stock_movements;
                DROP FUNCTION IF EXISTS inventory_test_fail_receipt_movement();
                """);
        }

        await using (var verifyRollback = await CreateContext(tenantId))
        {
            Assert.Empty(await verifyRollback.StockBalances.ToListAsync());
            Assert.Empty(await verifyRollback.StockMovements.ToListAsync());
            Assert.Empty(await verifyRollback.InventoryOperationRequests.ToListAsync());
        }

        var retry = await Receive(tenantId, warehouseId, variantId, 5, Guid.NewGuid(), key);
        Assert.True(retry.IsSuccess);
        await using var verify = await CreateContext(tenantId);
        Assert.Equal(5, (await verify.StockBalances.SingleAsync()).OnHandQuantity);
        Assert.Single(await verify.StockMovements.ToListAsync());
        Assert.Single(await verify.InventoryOperationRequests.ToListAsync());
    }

    [Fact]
    public async Task ReceiveStock_SameKeyAcrossTenantsIsIsolated()
    {
        var tenantId = Guid.NewGuid();
        var otherTenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var key = Guid.NewGuid();

        var first = await Receive(tenantId, warehouseId, variantId, 5, Guid.NewGuid(), key);
        var otherTenant = await Receive(otherTenantId, warehouseId, variantId, 5, Guid.NewGuid(), key);

        Assert.True(first.IsSuccess);
        Assert.True(otherTenant.IsSuccess);
        await using var tenantContext = await CreateContext(tenantId);
        await using var otherContext = await CreateContext(otherTenantId);
        Assert.Equal(5, (await tenantContext.StockBalances.SingleAsync()).OnHandQuantity);
        Assert.Equal(5, (await otherContext.StockBalances.SingleAsync()).OnHandQuantity);
        Assert.Single(await tenantContext.InventoryOperationRequests.ToListAsync());
        Assert.Single(await otherContext.InventoryOperationRequests.ToListAsync());
    }

    [Fact]
    public async Task AdjustAndReturn_RetriesAreDeduplicatedWithinTheirOperationTypes()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var sharedKey = Guid.NewGuid();
        var adjustReferenceId = Guid.NewGuid();
        var returnReferenceId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 10);

        var adjustFirst = await Adjust(tenantId, warehouseId, variantId, -1, adjustReferenceId, sharedKey);
        var adjustRetry = await Adjust(tenantId, warehouseId, variantId, -1, adjustReferenceId, sharedKey);
        var returnFirst = await Return(tenantId, warehouseId, variantId, 2, returnReferenceId, sharedKey);
        var returnRetry = await Return(tenantId, warehouseId, variantId, 2, returnReferenceId, sharedKey);

        Assert.True(adjustFirst.IsSuccess);
        Assert.True(adjustRetry.IsSuccess);
        Assert.True(returnFirst.IsSuccess);
        Assert.True(returnRetry.IsSuccess);
        Assert.Equal(adjustFirst.Value!.OnHandQuantity, adjustRetry.Value!.OnHandQuantity);
        Assert.Equal(returnFirst.Value!.OnHandQuantity, returnRetry.Value!.OnHandQuantity);
        await using var verify = await CreateContext(tenantId);
        Assert.Equal(11, (await verify.StockBalances.SingleAsync()).OnHandQuantity);
        Assert.Equal(2, await verify.StockMovements.CountAsync());
        Assert.Equal(2, await verify.InventoryOperationRequests.CountAsync());
    }

    [Fact]
    public async Task ReceiveStock_PersistsBalanceAndReferencedMovementTogether()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var referenceId = Guid.NewGuid();

        var result = await Receive(tenantId, warehouseId, variantId, 6, referenceId);

        Assert.True(result.IsSuccess);
        await using var verify = await CreateContext(tenantId);
        var balance = await verify.StockBalances.SingleAsync();
        var movement = await verify.StockMovements.SingleAsync();
        Assert.Equal(6, balance.OnHandQuantity);
        Assert.Equal(StockMovementType.Receipt, movement.Type);
        Assert.Equal(6, movement.QuantityChange);
        Assert.Equal(referenceId, movement.ReferenceId);
    }

    [Fact]
    public async Task ReceiveStock_MaximumQuantityMatchesPersistedBalanceMovementAndOutboxEvent()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();

        var result = await Receive(
            tenantId,
            warehouseId,
            variantId,
            InventoryQuantity.Maximum,
            Guid.NewGuid());

        Assert.True(result.IsSuccess);
        await using var verify = await CreateContext(tenantId);
        var balance = await verify.StockBalances.SingleAsync(item =>
            item.TenantId == tenantId && item.WarehouseId == warehouseId && item.VariantId == variantId);
        var movement = await verify.StockMovements.SingleAsync(item =>
            item.TenantId == tenantId && item.WarehouseId == warehouseId && item.VariantId == variantId);
        var outboxMessage = await verify.OutboxMessages
            .Where(item => item.EventType == typeof(StockReceivedIntegrationEvent).FullName)
            .ToListAsync();
        var matchingMessage = Assert.Single(outboxMessage.Where(item =>
            JsonSerializer.Deserialize<StockReceivedIntegrationEvent>(item.Payload)!.TenantId == tenantId));
        var integrationEvent = JsonSerializer.Deserialize<StockReceivedIntegrationEvent>(matchingMessage.Payload)!;

        Assert.Equal(InventoryQuantity.Maximum, balance.OnHandQuantity);
        Assert.Equal(balance.OnHandQuantity, movement.QuantityChange);
        Assert.Equal(balance.OnHandQuantity, integrationEvent.Quantity);
    }

    [Fact]
    public async Task ReceiveStock_AcceptsExtraTrailingZerosAndPersistsTheSameEventQuantity()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        const decimal quantity = 10.1230m;

        var result = await Receive(tenantId, warehouseId, variantId, quantity, Guid.NewGuid());

        Assert.True(result.IsSuccess);
        await using var verify = await CreateContext(tenantId);
        var balance = await verify.StockBalances.SingleAsync(item =>
            item.TenantId == tenantId && item.WarehouseId == warehouseId && item.VariantId == variantId);
        var movement = await verify.StockMovements.SingleAsync(item =>
            item.TenantId == tenantId && item.WarehouseId == warehouseId && item.VariantId == variantId);
        var message = (await verify.OutboxMessages
                .Where(item => item.EventType == typeof(StockReceivedIntegrationEvent).FullName)
                .ToListAsync())
            .Single(item => JsonSerializer.Deserialize<StockReceivedIntegrationEvent>(item.Payload)!.TenantId == tenantId);
        var integrationEvent = JsonSerializer.Deserialize<StockReceivedIntegrationEvent>(message.Payload)!;

        Assert.Equal(quantity, balance.OnHandQuantity);
        Assert.Equal(balance.OnHandQuantity, movement.QuantityChange);
        Assert.Equal(balance.OnHandQuantity, integrationEvent.Quantity);
    }

    [Fact]
    public async Task ReceiveStock_RejectsUnrepresentableQuantityWithoutPersistence()
    {
        foreach (var quantity in new[] { 10.1234m, 0.0001m, 1000000000000000m })
        {
            var tenantId = Guid.NewGuid();

            var result = await Receive(tenantId, Guid.NewGuid(), Guid.NewGuid(), quantity, Guid.NewGuid());

            Assert.Equal(InventoryError.InvalidQuantity, result.Error);
            await using var verify = await CreateContext(tenantId);
            Assert.Empty(await verify.StockBalances.Where(item => item.TenantId == tenantId).ToListAsync());
            Assert.Empty(await verify.StockMovements.Where(item => item.TenantId == tenantId).ToListAsync());
            var receivedEvents = await verify.OutboxMessages
                .Where(item => item.EventType == typeof(StockReceivedIntegrationEvent).FullName)
                .ToListAsync();
            Assert.DoesNotContain(receivedEvents, item =>
                JsonSerializer.Deserialize<StockReceivedIntegrationEvent>(item.Payload)!.TenantId == tenantId);
        }
    }

    [Fact]
    public async Task OtherQuantityMutationHandlers_RejectUnrepresentableQuantities()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var destinationWarehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();

        var reservation = await ReserveStock(
            tenantId,
            new ReserveStockCommand(Guid.NewGuid(), warehouseId, variantId, 10.1234m));
        var adjustment = await Adjust(tenantId, warehouseId, variantId, 0.0001m, Guid.NewGuid());
        var returned = await Return(tenantId, warehouseId, variantId, 1000000000000000m, Guid.NewGuid());
        var transfer = await Transfer(
            tenantId,
            new TransferStockCommand(
                warehouseId,
                destinationWarehouseId,
                variantId,
                0.0001m,
                Guid.NewGuid(),
                Guid.NewGuid()));

        Assert.Equal(InventoryError.InvalidQuantity, reservation.Error);
        Assert.Equal(InventoryError.InvalidQuantity, adjustment.Error);
        Assert.Equal(InventoryError.InvalidQuantity, returned.Error);
        Assert.Equal(InventoryError.InvalidQuantity, transfer.Error);
    }

    [Fact]
    public async Task AdjustStock_PersistsOnlyValidMovementAndBalance()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var referenceId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 5);

        var result = await Adjust(tenantId, warehouseId, variantId, -2, referenceId);

        Assert.True(result.IsSuccess);
        await using var verify = await CreateContext(tenantId);
        var balance = await verify.StockBalances.SingleAsync();
        var movement = await verify.StockMovements.SingleAsync();
        Assert.Equal(3, balance.OnHandQuantity);
        Assert.Equal(-2, movement.QuantityChange);
        Assert.Equal(StockMovementType.Adjustment, movement.Type);
        Assert.Equal(referenceId, movement.ReferenceId);
    }

    [Fact]
    public async Task AdjustStock_RejectsDecreaseBelowReservedWithoutPersistingMovement()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 5);
        var reservation = await ReserveStock(
            tenantId,
            new ReserveStockCommand(Guid.NewGuid(), warehouseId, variantId, 3));

        var result = await Adjust(tenantId, warehouseId, variantId, -3, Guid.NewGuid());

        Assert.Equal(InventoryError.InsufficientAvailableQuantity, result.Error);
        await using var verify = await CreateContext(tenantId);
        Assert.Equal(5, (await verify.StockBalances.SingleAsync()).OnHandQuantity);
        Assert.Empty(await verify.StockMovements.ToListAsync());
        Assert.Equal(StockReservationStatus.Reserved, reservation.Value!.Status);
    }

    [Fact]
    public async Task ReturnStock_IncreasesBalanceAndRecordsReturnMovement()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var returnId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 2);

        var result = await Return(tenantId, warehouseId, variantId, 4, returnId);

        Assert.True(result.IsSuccess);
        await using var verify = await CreateContext(tenantId);
        Assert.Equal(6, (await verify.StockBalances.SingleAsync()).OnHandQuantity);
        var movement = await verify.StockMovements.SingleAsync();
        Assert.Equal(StockMovementType.Return, movement.Type);
        Assert.Equal(4, movement.QuantityChange);
        Assert.Equal(returnId, movement.ReferenceId);
    }

    [Fact]
    public async Task ReturnStock_RejectsNonPositiveQuantity()
    {
        var tenantId = Guid.NewGuid();
        var result = await Return(tenantId, Guid.NewGuid(), Guid.NewGuid(), 0, Guid.NewGuid());

        Assert.Equal(InventoryError.InvalidQuantity, result.Error);
        await using var verify = await CreateContext(tenantId);
        Assert.Empty(await verify.StockBalances.ToListAsync());
        Assert.Empty(await verify.StockMovements.ToListAsync());
    }

    [Fact]
    public async Task TransferStock_AtomicallyMovesStockAndRecordsPairedMovements()
    {
        var tenantId = Guid.NewGuid();
        var sourceWarehouseId = Guid.NewGuid();
        var destinationWarehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var transferId = Guid.NewGuid();
        await SeedBalance(tenantId, sourceWarehouseId, variantId, 8);

        var result = await Transfer(
            tenantId,
            new TransferStockCommand(
                sourceWarehouseId, destinationWarehouseId, variantId, 3, transferId, Guid.NewGuid()));

        Assert.True(result.IsSuccess);
        await using var verify = await CreateContext(tenantId);
        var balances = await verify.StockBalances.ToDictionaryAsync(balance => balance.WarehouseId);
        Assert.Equal(5, balances[sourceWarehouseId].OnHandQuantity);
        Assert.Equal(3, balances[destinationWarehouseId].OnHandQuantity);
        var movements = await verify.StockMovements
            .Where(movement => movement.ReferenceId == transferId)
            .OrderBy(movement => movement.Type)
            .ToListAsync();
        Assert.Equal(2, movements.Count);
        Assert.Contains(movements, movement =>
            movement.Type == StockMovementType.TransferOut &&
            movement.WarehouseId == sourceWarehouseId &&
            movement.QuantityChange == -3);
        Assert.Contains(movements, movement =>
            movement.Type == StockMovementType.TransferIn &&
            movement.WarehouseId == destinationWarehouseId &&
            movement.QuantityChange == 3);
    }

    [Fact]
    public async Task TransferStock_RetryCreatesOneMovementPairAndChangesBalancesOnce()
    {
        var tenantId = Guid.NewGuid();
        var sourceWarehouseId = Guid.NewGuid();
        var destinationWarehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var transferId = Guid.NewGuid();
        var key = Guid.NewGuid();
        await SeedBalance(tenantId, sourceWarehouseId, variantId, 8);
        var command = new TransferStockCommand(
            sourceWarehouseId, destinationWarehouseId, variantId, 3, transferId, key);

        var first = await Transfer(tenantId, command);
        var retry = await Transfer(tenantId, command);
        var conflictingRetry = await Transfer(
            tenantId,
            command with { Quantity = 4 });

        Assert.True(first.IsSuccess);
        Assert.True(retry.IsSuccess);
        Assert.Equal(first.Value, retry.Value);
        Assert.Equal(InventoryError.IdempotencyConflict, conflictingRetry.Error);
        await using var verify = await CreateContext(tenantId);
        var balances = await verify.StockBalances.ToDictionaryAsync(balance => balance.WarehouseId);
        Assert.Equal(5, balances[sourceWarehouseId].OnHandQuantity);
        Assert.Equal(3, balances[destinationWarehouseId].OnHandQuantity);
        Assert.Equal(2, await verify.StockMovements.CountAsync());
        Assert.Single(await verify.InventoryOperationRequests.ToListAsync());
    }

    [Fact]
    public async Task TransferStock_RejectsInsufficientSourceWithoutCreatingDestinationOrMovements()
    {
        var tenantId = Guid.NewGuid();
        var sourceWarehouseId = Guid.NewGuid();
        var destinationWarehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        await SeedBalance(tenantId, sourceWarehouseId, variantId, 2);

        var result = await Transfer(
            tenantId,
            new TransferStockCommand(
                sourceWarehouseId, destinationWarehouseId, variantId, 3, Guid.NewGuid(), Guid.NewGuid()));

        Assert.Equal(InventoryError.InsufficientAvailableQuantity, result.Error);
        await using var verify = await CreateContext(tenantId);
        Assert.Single(await verify.StockBalances.ToListAsync());
        Assert.Empty(await verify.StockMovements.ToListAsync());
    }

    [Fact]
    public async Task TransferStock_RollsBackBalancesAndOperationRequestWhenMovementPersistenceFails()
    {
        var tenantId = Guid.NewGuid();
        var sourceWarehouseId = Guid.NewGuid();
        var destinationWarehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var command = new TransferStockCommand(
            sourceWarehouseId,
            destinationWarehouseId,
            variantId,
            3,
            Guid.NewGuid(),
            Guid.NewGuid());
        await SeedBalance(tenantId, sourceWarehouseId, variantId, 8);

        await using (var setup = await CreateContext(tenantId))
        {
            await setup.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION inventory_test_fail_transfer_movement() RETURNS trigger AS $$
                BEGIN
                    IF NEW.type IN ('TransferIn', 'TransferOut') THEN
                        RAISE EXCEPTION 'injected transfer movement failure';
                    END IF;
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;
                CREATE TRIGGER inventory_test_fail_transfer_movement_insert
                BEFORE INSERT ON stock_movements
                FOR EACH ROW EXECUTE FUNCTION inventory_test_fail_transfer_movement();
                """);
        }

        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(() => Transfer(tenantId, command));
        }
        finally
        {
            await using var cleanup = await CreateContext(tenantId);
            await cleanup.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS inventory_test_fail_transfer_movement_insert ON stock_movements;
                DROP FUNCTION IF EXISTS inventory_test_fail_transfer_movement();
                """);
        }

        await using var verify = await CreateContext(tenantId);
        var source = await verify.StockBalances.SingleAsync();
        Assert.Equal(8, source.OnHandQuantity);
        Assert.Empty(await verify.StockMovements.ToListAsync());
        Assert.Empty(await verify.InventoryOperationRequests.ToListAsync());

        var retry = await Transfer(tenantId, command);
        Assert.True(retry.IsSuccess);
        await using var verifyRetry = await CreateContext(tenantId);
        var balances = await verifyRetry.StockBalances.ToDictionaryAsync(balance => balance.WarehouseId);
        Assert.Equal(5, balances[sourceWarehouseId].OnHandQuantity);
        Assert.Equal(3, balances[destinationWarehouseId].OnHandQuantity);
        Assert.Equal(2, await verifyRetry.StockMovements.CountAsync());
        Assert.Single(await verifyRetry.InventoryOperationRequests.ToListAsync());
    }

    [Fact]
    public async Task TransferStock_RejectsSameWarehouse()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var result = await Transfer(
            tenantId,
            new TransferStockCommand(
                warehouseId, warehouseId, Guid.NewGuid(), 1, Guid.NewGuid(), Guid.NewGuid()));

        Assert.Equal(InventoryError.InvalidTransfer, result.Error);
    }

    [Fact]
    public async Task FulfillmentMovementReferencesTheReservation()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 5);
        var reservation = await ReserveStock(
            tenantId,
            new ReserveStockCommand(Guid.NewGuid(), warehouseId, variantId, 2));
        Assert.True(reservation.IsSuccess);

        var fulfilled = await Fulfill(tenantId, reservation.Value!.Id);

        Assert.True(fulfilled.IsSuccess);
        await using var verify = await CreateContext(tenantId);
        var movement = await verify.StockMovements.SingleAsync();
        Assert.Equal(reservation.Value.Id, movement.ReferenceId);
        Assert.Equal(StockMovementType.Dispatch, movement.Type);
    }

    private async Task<InventoryResult<StockBalance>> Receive(
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        decimal quantity,
        Guid referenceId,
        Guid? idempotencyKey = null)
    {
        await using var dbContext = await CreateContext(tenantId);
        var handler = new ReceiveStockCommandHandler(
            new TestTenantContext(tenantId),
            new StockBalanceRepository(dbContext),
            new StockMovementRepository(dbContext),
            new OutboxMessageRepository(dbContext),
            new InventoryOperationRequestRepository(dbContext),
            dbContext);
        return await handler.Handle(
            new ReceiveStockCommand(
                warehouseId, variantId, quantity, idempotencyKey ?? Guid.NewGuid(), referenceId),
            CancellationToken.None);
    }

    private async Task<InventoryResult<StockBalance>> Adjust(
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        decimal quantityChange,
        Guid referenceId,
        Guid? idempotencyKey = null)
    {
        await using var dbContext = await CreateContext(tenantId);
        var handler = new AdjustStockCommandHandler(
            new TestTenantContext(tenantId),
            new StockBalanceRepository(dbContext),
            new StockMovementRepository(dbContext),
            new InventoryOperationRequestRepository(dbContext),
            dbContext);
        return await handler.Handle(
            new AdjustStockCommand(
                warehouseId, variantId, quantityChange, idempotencyKey ?? Guid.NewGuid(), referenceId),
            CancellationToken.None);
    }

    private async Task<InventoryResult<StockBalance>> Return(
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        decimal quantity,
        Guid referenceId,
        Guid? idempotencyKey = null)
    {
        await using var dbContext = await CreateContext(tenantId);
        var handler = new ReturnStockCommandHandler(
            new TestTenantContext(tenantId),
            new StockBalanceRepository(dbContext),
            new StockMovementRepository(dbContext),
            new InventoryOperationRequestRepository(dbContext),
            dbContext);
        return await handler.Handle(
            new ReturnStockCommand(
                warehouseId, variantId, quantity, idempotencyKey ?? Guid.NewGuid(), referenceId),
            CancellationToken.None);
    }

    private async Task<InventoryResult<StockTransferResult>> Transfer(
        Guid tenantId,
        TransferStockCommand command)
    {
        await using var dbContext = await CreateContext(tenantId);
        var handler = new TransferStockCommandHandler(
            new TestTenantContext(tenantId),
            new StockBalanceRepository(dbContext),
            new StockMovementRepository(dbContext),
            new InventoryOperationRequestRepository(dbContext),
            dbContext);
        return await handler.Handle(command, CancellationToken.None);
    }

    private async Task<InventoryResult<StockReservation>> ReserveStock(
        Guid tenantId,
        ReserveStockCommand command)
    {
        await using var dbContext = await CreateContext(tenantId);
        var handler = new ReserveStockCommandHandler(
            new TestTenantContext(tenantId),
            new StockBalanceRepository(dbContext),
            new StockReservationRepository(dbContext),
            new OutboxMessageRepository(dbContext),
            dbContext);
        return await handler.Handle(command, CancellationToken.None);
    }

    private async Task<InventoryResult<StockReservation>> Fulfill(Guid tenantId, Guid reservationId)
    {
        await using var dbContext = await CreateContext(tenantId);
        var handler = new FulfillStockReservationCommandHandler(
            new TestTenantContext(tenantId),
            new StockBalanceRepository(dbContext),
            new StockMovementRepository(dbContext),
            new StockReservationRepository(dbContext),
            new OutboxMessageRepository(dbContext),
            dbContext);
        return await handler.Handle(new FulfillStockReservationCommand(reservationId), CancellationToken.None);
    }

    private async Task SeedBalance(Guid tenantId, Guid warehouseId, Guid variantId, decimal quantity)
    {
        await using var dbContext = await CreateContext(tenantId);
        await dbContext.StockBalances.AddAsync(StockBalance.Create(tenantId, warehouseId, variantId, quantity));
        await dbContext.SaveChangesAsync();
    }

    private async Task<InventoryDbContext> CreateContext(Guid tenantId)
    {
        var dbContext = fixture.CreateDbContext(tenantId, new TestTenantContext(tenantId));
        await dbContext.Database.MigrateAsync();
        return dbContext;
    }

    private sealed class TestTenantContext(Guid tenantId) : IInventoryTenantContext
    {
        public Guid TenantId { get; } = tenantId;
    }
}
