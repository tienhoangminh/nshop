using Microsoft.EntityFrameworkCore;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Domain;
using nShop.Inventory.Infrastructure.Persistence;
using nShop.Inventory.Infrastructure.Persistence.Repositories;

namespace nShop.Inventory.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class InventoryPersistenceTests(PostgreSqlFixture fixture)
{
    [Fact]
    public async Task StockBalance_CanBeCreatedAndRetrievedWithDerivedAvailableQuantity()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        await using var dbContext = await CreateMigratedContext(tenantId);
        var repository = new StockBalanceRepository(dbContext);
        var balance = StockBalance.Create(tenantId, warehouseId, variantId, 10);
        balance.Reserve(4);

        await repository.AddAsync(balance, CancellationToken.None);
        await SaveAsync(dbContext);
        dbContext.ChangeTracker.Clear();

        var retrieved = await repository.GetAsync(
            tenantId,
            warehouseId,
            variantId,
            CancellationToken.None);

        Assert.NotNull(retrieved);
        Assert.Equal(10, retrieved.OnHandQuantity);
        Assert.Equal(4, retrieved.ReservedQuantity);
        Assert.Equal(6, retrieved.AvailableQuantity);
    }

    [Fact]
    public async Task Reservation_CanBeCreatedAndRetrievedByRequestId()
    {
        var tenantId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        await using var dbContext = await CreateMigratedContext(tenantId);
        var repository = new StockReservationRepository(dbContext);
        var reservation = StockReservation.Create(
            requestId,
            tenantId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            3);

        await repository.AddAsync(reservation, CancellationToken.None);
        await SaveAsync(dbContext);
        dbContext.ChangeTracker.Clear();

        var retrieved = await repository.GetByRequestIdAsync(
            tenantId,
            requestId,
            CancellationToken.None);

        Assert.NotNull(retrieved);
        Assert.Equal(reservation.Id, retrieved.Id);
        Assert.Equal(requestId, retrieved.ReservationRequestId);
        Assert.Equal(StockReservationStatus.Reserved, retrieved.Status);

        retrieved.Release();
        await repository.UpdateAsync(retrieved, CancellationToken.None);
        await SaveAsync(dbContext);
        dbContext.ChangeTracker.Clear();

        var updated = await repository.GetAsync(tenantId, reservation.Id, CancellationToken.None);
        Assert.NotNull(updated);
        Assert.Equal(StockReservationStatus.Released, updated.Status);
        Assert.NotNull(updated.ReleasedAt);
    }

    [Fact]
    public async Task ReservationRequestLookup_IsIsolatedWhenTenantsReuseRequestId()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var reservationA = StockReservation.Create(
            requestId,
            tenantA,
            Guid.NewGuid(),
            Guid.NewGuid(),
            1);
        var reservationB = StockReservation.Create(
            requestId,
            tenantB,
            Guid.NewGuid(),
            Guid.NewGuid(),
            2);

        await using (var tenantADb = await CreateMigratedContext(tenantA))
        {
            await tenantADb.StockReservations.AddAsync(reservationA);
            await SaveAsync(tenantADb);
        }

        await using (var tenantBDb = await CreateMigratedContext(tenantB))
        {
            await tenantBDb.StockReservations.AddAsync(reservationB);
            await SaveAsync(tenantBDb);
        }

        await using (var tenantADb = await CreateMigratedContext(tenantA))
        {
            var repository = new StockReservationRepository(tenantADb);

            var ownReservation = await repository.GetByRequestIdAsync(
                tenantA,
                requestId,
                CancellationToken.None);
            var otherTenantReservation = await repository.GetByRequestIdAsync(
                tenantB,
                requestId,
                CancellationToken.None);

            Assert.NotNull(ownReservation);
            Assert.Equal(reservationA.Id, ownReservation.Id);
            Assert.Null(otherTenantReservation);
        }

        await using (var tenantBDb = await CreateMigratedContext(tenantB))
        {
            var repository = new StockReservationRepository(tenantBDb);

            var ownReservation = await repository.GetByRequestIdAsync(
                tenantB,
                requestId,
                CancellationToken.None);
            var otherTenantReservation = await repository.GetByRequestIdAsync(
                tenantA,
                requestId,
                CancellationToken.None);

            Assert.NotNull(ownReservation);
            Assert.Equal(reservationB.Id, ownReservation.Id);
            Assert.Null(otherTenantReservation);
        }
    }

    [Fact]
    public async Task StockMovement_CanBePersistedAndRetrieved()
    {
        var tenantId = Guid.NewGuid();
        await using var dbContext = await CreateMigratedContext(tenantId);
        var repository = new StockMovementRepository(dbContext);
        var movement = StockMovement.Create(
            tenantId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            StockMovementType.Receipt,
            2,
            Guid.NewGuid());

        await repository.AddAsync(movement, CancellationToken.None);
        await SaveAsync(dbContext);
        dbContext.ChangeTracker.Clear();

        var retrieved = await dbContext.StockMovements.SingleAsync(
            item => item.Id == movement.Id);

        Assert.Equal(StockMovementType.Receipt, retrieved.Type);
        Assert.Equal(2, retrieved.QuantityChange);
    }

    [Fact]
    public async Task RepositoryQueriesAreIsolatedByTenant()
    {
        var tenantId = Guid.NewGuid();
        var otherTenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        await using (var tenantDb = await CreateMigratedContext(tenantId))
        {
            var balance = StockBalance.Create(tenantId, warehouseId, variantId, 3);
            var reservation = StockReservation.Create(
                Guid.NewGuid(),
                tenantId,
                warehouseId,
                variantId,
                1);
            var movement = StockMovement.Create(
                tenantId,
                warehouseId,
                variantId,
                StockMovementType.Receipt,
                3,
                Guid.NewGuid());

            await tenantDb.StockBalances.AddAsync(balance);
            await tenantDb.StockReservations.AddAsync(reservation);
            await tenantDb.StockMovements.AddAsync(movement);
            await SaveAsync(tenantDb);
        }

        await using var otherTenantDb = await CreateMigratedContext(otherTenantId);
        Assert.Null(await new StockBalanceRepository(otherTenantDb).GetAsync(
            tenantId,
            warehouseId,
            variantId,
            CancellationToken.None));
        Assert.Null(await new StockReservationRepository(otherTenantDb).GetAsync(
            tenantId,
            (await GetReservationId(tenantId, warehouseId, variantId)),
            CancellationToken.None));
        Assert.Empty(await otherTenantDb.StockMovements.ToListAsync());
    }

    [Fact]
    public async Task StockBalanceGetForUpdate_DoesNotExposeOrChangeAnotherTenantsRow()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        await using (var tenantADb = await CreateMigratedContext(tenantA))
        {
            await tenantADb.StockBalances.AddAsync(
                StockBalance.Create(tenantA, warehouseId, variantId, 5));
            await SaveAsync(tenantADb);
        }

        await using (var tenantBDb = await CreateMigratedContext(tenantB))
        {
            var result = await new StockBalanceRepository(tenantBDb).GetForUpdateAsync(
                tenantB,
                warehouseId,
                variantId,
                CancellationToken.None);
            Assert.Null(result);
        }

        await using var verify = await CreateMigratedContext(tenantA);
        var unchanged = await verify.StockBalances.SingleAsync();
        Assert.Equal(tenantA, unchanged.TenantId);
        Assert.Equal(5, unchanged.OnHandQuantity);
    }

    [Fact]
    public async Task StockReservationGetForUpdate_DoesNotExposeOrChangeAnotherTenantsRow()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var reservation = StockReservation.Create(
            Guid.NewGuid(),
            tenantA,
            Guid.NewGuid(),
            Guid.NewGuid(),
            2);
        await using (var tenantADb = await CreateMigratedContext(tenantA))
        {
            await tenantADb.StockReservations.AddAsync(reservation);
            await SaveAsync(tenantADb);
        }

        await using (var tenantBDb = await CreateMigratedContext(tenantB))
        {
            var result = await new StockReservationRepository(tenantBDb).GetForUpdateAsync(
                tenantB,
                reservation.Id,
                CancellationToken.None);
            Assert.Null(result);
        }

        await using var verify = await CreateMigratedContext(tenantA);
        var unchanged = await verify.StockReservations.SingleAsync();
        Assert.Equal(tenantA, unchanged.TenantId);
        Assert.Equal(StockReservationStatus.Reserved, unchanged.Status);
    }

    [Fact]
    public async Task StockBalance_EnforcesTenantWarehouseVariantUniqueness()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        await using (var first = await CreateMigratedContext(tenantId))
        {
            await first.StockBalances.AddAsync(StockBalance.Create(tenantId, warehouseId, variantId, 1));
            await SaveAsync(first);
        }

        await using var second = await CreateMigratedContext(tenantId);
        await second.StockBalances.AddAsync(StockBalance.Create(tenantId, warehouseId, variantId, 2));

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(second));
    }

    [Fact]
    public async Task Reservation_EnforcesRequestIdUniquenessWithinTenant()
    {
        var tenantId = Guid.NewGuid();
        var otherTenantId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        await using (var first = await CreateMigratedContext(tenantId))
        {
            await first.StockReservations.AddAsync(CreateReservation(tenantId, requestId));
            await SaveAsync(first);
        }

        await using var second = await CreateMigratedContext(tenantId);
        await second.StockReservations.AddAsync(CreateReservation(tenantId, requestId));

        await Assert.ThrowsAsync<DbUpdateException>(() => SaveAsync(second));

        await using var otherTenant = await CreateMigratedContext(otherTenantId);
        await otherTenant.StockReservations.AddAsync(CreateReservation(otherTenantId, requestId));
        await SaveAsync(otherTenant);
    }

    [Fact]
    public async Task StockMovement_CannotBeUpdatedOrDeletedThroughDbContext()
    {
        var tenantId = Guid.NewGuid();
        await using var dbContext = await CreateMigratedContext(tenantId);
        var movement = StockMovement.Create(
            tenantId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            StockMovementType.Receipt,
            2,
            Guid.NewGuid());
        await dbContext.StockMovements.AddAsync(movement);
        await SaveAsync(dbContext);

        dbContext.Entry(movement).State = EntityState.Modified;
        await Assert.ThrowsAsync<InvalidOperationException>(() => SaveAsync(dbContext));

        dbContext.Entry(movement).State = EntityState.Deleted;
        await Assert.ThrowsAsync<InvalidOperationException>(() => SaveAsync(dbContext));
    }

    [Fact]
    public async Task StockBalance_WrongTenantUpdatesAndDeletesAreRejectedAndSameTenantChangesWork()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var balance = StockBalance.Create(tenantA, Guid.NewGuid(), Guid.NewGuid(), 1);
        await using (var setup = await CreateMigratedContext(tenantA))
        {
            await setup.StockBalances.AddAsync(balance);
            await SaveAsync(setup);
        }

        var detached = await LoadBalanceNoTracking(tenantA, balance.WarehouseId, balance.VariantId);
        await AssertWrongTenantStateRejected(tenantB, detached, EntityState.Modified);
        await AssertWrongTenantStateRejected(tenantB, detached, EntityState.Deleted);

        await using (var sameTenant = await CreateMigratedContext(tenantA))
        {
            var tracked = await sameTenant.StockBalances.SingleAsync();
            tracked.Receive(1);
            await SaveAsync(sameTenant);
        }

        await using (var verify = await CreateMigratedContext(tenantA))
        {
            Assert.Equal(2, (await verify.StockBalances.SingleAsync()).OnHandQuantity);
        }

        await using (var sameTenant = await CreateMigratedContext(tenantA))
        {
            sameTenant.StockBalances.Remove(await sameTenant.StockBalances.SingleAsync());
            await SaveAsync(sameTenant);
        }

        await using var verifyDelete = await CreateMigratedContext(tenantA);
        Assert.Empty(await verifyDelete.StockBalances.ToListAsync());
    }

    [Fact]
    public async Task StockReservation_WrongTenantUpdatesAndDeletesAreRejectedAndSameTenantChangesWork()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var reservation = StockReservation.Create(
            Guid.NewGuid(),
            tenantA,
            Guid.NewGuid(),
            Guid.NewGuid(),
            1);
        await using (var setup = await CreateMigratedContext(tenantA))
        {
            await setup.StockReservations.AddAsync(reservation);
            await SaveAsync(setup);
        }

        var detached = await LoadReservationNoTracking(tenantA, reservation.Id);
        await AssertWrongTenantStateRejected(tenantB, detached, EntityState.Modified);
        await AssertWrongTenantStateRejected(tenantB, detached, EntityState.Deleted);

        await using (var sameTenant = await CreateMigratedContext(tenantA))
        {
            var tracked = await sameTenant.StockReservations.SingleAsync();
            tracked.Release();
            await SaveAsync(sameTenant);
        }

        await using (var verify = await CreateMigratedContext(tenantA))
        {
            Assert.Equal(StockReservationStatus.Released,
                (await verify.StockReservations.SingleAsync()).Status);
        }

        await using (var sameTenant = await CreateMigratedContext(tenantA))
        {
            sameTenant.StockReservations.Remove(await sameTenant.StockReservations.SingleAsync());
            await SaveAsync(sameTenant);
        }

        await using var verifyDelete = await CreateMigratedContext(tenantA);
        Assert.Empty(await verifyDelete.StockReservations.ToListAsync());
    }

    [Fact]
    public async Task StockMovement_WrongTenantUpdatesAndDeletesAreRejected()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var movement = StockMovement.Create(
            tenantA,
            Guid.NewGuid(),
            Guid.NewGuid(),
            StockMovementType.Receipt,
            1,
            Guid.NewGuid());
        await using (var setup = await CreateMigratedContext(tenantA))
        {
            await setup.StockMovements.AddAsync(movement);
            await SaveAsync(setup);
        }

        var detached = await LoadMovementNoTracking(tenantA, movement.Id);
        await AssertWrongTenantStateRejected(tenantB, detached, EntityState.Modified);
        await AssertWrongTenantStateRejected(tenantB, detached, EntityState.Deleted);

        await using var wrongTenantInsert = await CreateMigratedContext(tenantB);
        await wrongTenantInsert.StockMovements.AddAsync(StockMovement.Create(
            tenantA,
            Guid.NewGuid(),
            Guid.NewGuid(),
            StockMovementType.Receipt,
            1,
            Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SaveAsync(wrongTenantInsert));
    }

    [Fact]
    public async Task InventoryOperationRequestRecord_WrongTenantUpdatesAndDeletesAreRejectedAndSameTenantChangesWork()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var operation = InventoryOperationRequestRecord.Create(
            tenantA,
            "ReceiveStock",
            Guid.NewGuid(),
            new string('a', 64),
            "{}",
            DateTimeOffset.UtcNow);
        await using (var setup = await CreateMigratedContext(tenantA))
        {
            await setup.InventoryOperationRequests.AddAsync(operation);
            await SaveAsync(setup);
        }

        var detached = await LoadOperationNoTracking(tenantA, operation.IdempotencyKey);
        await AssertWrongTenantStateRejected(tenantB, detached, EntityState.Modified);
        await AssertWrongTenantStateRejected(tenantB, detached, EntityState.Deleted);

        await using (var sameTenant = await CreateMigratedContext(tenantA))
        {
            var tracked = await sameTenant.InventoryOperationRequests.SingleAsync();
            sameTenant.Entry(tracked).State = EntityState.Modified;
            await SaveAsync(sameTenant);
        }

        await using (var sameTenant = await CreateMigratedContext(tenantA))
        {
            sameTenant.InventoryOperationRequests.Remove(
                await sameTenant.InventoryOperationRequests.SingleAsync());
            await SaveAsync(sameTenant);
        }

        await using var verifyDelete = await CreateMigratedContext(tenantA);
        Assert.Empty(await verifyDelete.InventoryOperationRequests.ToListAsync());
    }

    private async Task<InventoryDbContext> CreateMigratedContext(Guid tenantId)
    {
        var dbContext = fixture.CreateDbContext(tenantId);
        await dbContext.Database.MigrateAsync();
        return dbContext;
    }

    private async Task<Guid> GetReservationId(Guid tenantId, Guid warehouseId, Guid variantId)
    {
        await using var tenantDb = await CreateMigratedContext(tenantId);
        var reservation = await tenantDb.StockReservations.SingleAsync(item =>
            item.WarehouseId == warehouseId && item.VariantId == variantId);
        return reservation.Id;
    }

    private async Task<StockBalance> LoadBalanceNoTracking(
        Guid tenantId,
        Guid warehouseId,
        Guid variantId)
    {
        await using var dbContext = await CreateMigratedContext(tenantId);
        return await dbContext.StockBalances.AsNoTracking().SingleAsync(balance =>
            balance.WarehouseId == warehouseId && balance.VariantId == variantId);
    }

    private async Task<StockReservation> LoadReservationNoTracking(Guid tenantId, Guid id)
    {
        await using var dbContext = await CreateMigratedContext(tenantId);
        return await dbContext.StockReservations.AsNoTracking().SingleAsync(reservation =>
            reservation.Id == id);
    }

    private async Task<StockMovement> LoadMovementNoTracking(Guid tenantId, Guid id)
    {
        await using var dbContext = await CreateMigratedContext(tenantId);
        return await dbContext.StockMovements.AsNoTracking().SingleAsync(movement =>
            movement.Id == id);
    }

    private async Task<InventoryOperationRequestRecord> LoadOperationNoTracking(
        Guid tenantId,
        Guid idempotencyKey)
    {
        await using var dbContext = await CreateMigratedContext(tenantId);
        return await dbContext.InventoryOperationRequests.AsNoTracking().SingleAsync(request =>
            request.IdempotencyKey == idempotencyKey);
    }

    private async Task AssertWrongTenantStateRejected(
        Guid tenantId,
        object entity,
        EntityState state)
    {
        await using var dbContext = await CreateMigratedContext(tenantId);
        dbContext.Attach(entity);
        dbContext.Entry(entity).State = state;
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => SaveAsync(dbContext));
        Assert.Equal(
            entity is StockMovement
                ? "Persisted stock movements are immutable."
                : "Inventory changes must belong to the current tenant.",
            exception.Message);
    }

    private static StockReservation CreateReservation(Guid tenantId, Guid requestId) =>
        StockReservation.Create(
            requestId,
            tenantId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            1);

    private static async Task SaveAsync(InventoryDbContext dbContext)
    {
        await ((IInventoryUnitOfWork)dbContext).SaveChangesAsync(CancellationToken.None);
    }
}
