using nShop.Inventory.Domain;

namespace nShop.Inventory.Application.Abstractions;

public interface IStockMovementRepository
{
    Task AddAsync(StockMovement movement, CancellationToken cancellationToken);
}
