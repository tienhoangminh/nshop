using Microsoft.EntityFrameworkCore;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Infrastructure.Persistence.Repositories;

public sealed class StockBalanceRepository(InventoryDbContext dbContext) : IStockBalanceRepository
{
    public async Task AcquireLockAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        CancellationToken cancellationToken)
    {
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext({tenantId.ToString()}), hashtext({warehouseId.ToString() + ":" + variantId.ToString()}))",
            cancellationToken);
    }

    public Task<StockBalance?> GetAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        CancellationToken cancellationToken) =>
        dbContext.StockBalances.SingleOrDefaultAsync(
            balance =>
                balance.TenantId == tenantId &&
                balance.WarehouseId == warehouseId &&
                balance.VariantId == variantId,
            cancellationToken);

    public async Task<StockBalance?> GetForUpdateAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        CancellationToken cancellationToken) =>
        await dbContext.StockBalances
            .FromSqlInterpolated($"""
                SELECT * FROM stock_balances
                WHERE tenant_id = {tenantId}
                  AND warehouse_id = {warehouseId}
                  AND variant_id = {variantId}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task AddAsync(StockBalance balance, CancellationToken cancellationToken)
    {
        await dbContext.StockBalances.AddAsync(balance, cancellationToken);
    }

    public Task UpdateAsync(StockBalance balance, CancellationToken cancellationToken)
    {
        dbContext.StockBalances.Update(balance);
        return Task.CompletedTask;
    }
}
