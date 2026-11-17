using Microsoft.EntityFrameworkCore;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Domain;
using nShop.Inventory.Infrastructure.Persistence.Configurations;

namespace nShop.Inventory.Infrastructure.Persistence;

public sealed class InventoryDbContext(
    DbContextOptions<InventoryDbContext> options,
    IInventoryTenantContext tenantContext) : DbContext(options), IInventoryUnitOfWork
{
    private readonly IInventoryTenantContext _tenantContext = tenantContext;

    public DbSet<StockBalance> StockBalances => Set<StockBalance>();
    public DbSet<StockReservation> StockReservations => Set<StockReservation>();
    public DbSet<StockMovement> StockMovements => Set<StockMovement>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InventoryOperationRequestRecord> InventoryOperationRequests =>
        Set<InventoryOperationRequestRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new StockBalanceConfiguration());
        modelBuilder.ApplyConfiguration(new StockReservationConfiguration());
        modelBuilder.ApplyConfiguration(new StockMovementConfiguration());
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());
        modelBuilder.ApplyConfiguration(new InventoryOperationRequestRecordConfiguration());

        modelBuilder.Entity<StockBalance>()
            .HasQueryFilter(balance => balance.TenantId == _tenantContext.TenantId);
        modelBuilder.Entity<StockReservation>()
            .HasQueryFilter(reservation => reservation.TenantId == _tenantContext.TenantId);
        modelBuilder.Entity<StockMovement>()
            .HasQueryFilter(movement => movement.TenantId == _tenantContext.TenantId);
        modelBuilder.Entity<InventoryOperationRequestRecord>()
            .HasQueryFilter(request => request.TenantId == _tenantContext.TenantId);

        base.OnModelCreating(modelBuilder);
    }

    public override int SaveChanges()
    {
        ValidateTrackedChanges();
        return base.SaveChanges();
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ValidateTrackedChanges();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        ValidateTrackedChanges();
        return base.SaveChangesAsync(cancellationToken);
    }

    public override Task<int> SaveChangesAsync(
        bool acceptAllChangesOnSuccess,
        CancellationToken cancellationToken = default)
    {
        ValidateTrackedChanges();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    async Task IInventoryUnitOfWork.SaveChangesAsync(CancellationToken cancellationToken)
    {
        await SaveChangesAsync(cancellationToken);
    }

    async Task<IInventoryTransaction> IInventoryUnitOfWork.BeginTransactionAsync(
        CancellationToken cancellationToken)
    {
        var transaction = await Database.BeginTransactionAsync(cancellationToken);
        return new InventoryTransaction(transaction);
    }

    private void ValidateTrackedChanges()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.Entity is StockMovement &&
                entry.State is EntityState.Modified or EntityState.Deleted)
            {
                throw new InvalidOperationException("Persisted stock movements are immutable.");
            }

            if (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted &&
                entry.Entity is StockBalance or StockReservation or StockMovement or InventoryOperationRequestRecord)
            {
                var entityTenantId = entry.Entity switch
                {
                    StockBalance balance => balance.TenantId,
                    StockReservation reservation => reservation.TenantId,
                    StockMovement movement => movement.TenantId,
                    InventoryOperationRequestRecord request => request.TenantId,
                    _ => throw new InvalidOperationException("Unsupported inventory entity.")
                };
                if (_tenantContext.TenantId == Guid.Empty || entityTenantId != _tenantContext.TenantId)
                {
                    throw new InvalidOperationException("Inventory changes must belong to the current tenant.");
                }
            }
        }
    }

    private sealed class InventoryTransaction(
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction) : IInventoryTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken) =>
            transaction.CommitAsync(cancellationToken);

        public ValueTask DisposeAsync() => transaction.DisposeAsync();
    }
}
