using nShop.Inventory.Domain;

namespace nShop.Inventory.Application.Abstractions;

public interface IStockBalanceRepository
{
    Task AcquireLockAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        CancellationToken cancellationToken);

    Task<StockBalance?> GetAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        CancellationToken cancellationToken);

    Task<StockBalance?> GetForUpdateAsync(
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        CancellationToken cancellationToken);

    Task AddAsync(StockBalance balance, CancellationToken cancellationToken);

    Task UpdateAsync(StockBalance balance, CancellationToken cancellationToken);
}
