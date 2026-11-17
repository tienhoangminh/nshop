namespace nShop.Inventory.Application.Abstractions;

public interface IInventoryUnitOfWork
{
    Task SaveChangesAsync(CancellationToken cancellationToken);

    Task<IInventoryTransaction> BeginTransactionAsync(CancellationToken cancellationToken);
}
