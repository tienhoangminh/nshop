using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Infrastructure.Persistence.Repositories;

public sealed class StockMovementRepository(InventoryDbContext dbContext) : IStockMovementRepository
{
    public async Task AddAsync(StockMovement movement, CancellationToken cancellationToken)
    {
        await dbContext.StockMovements.AddAsync(movement, cancellationToken);
    }
}
