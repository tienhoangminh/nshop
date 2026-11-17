using MediatR;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Application.Outcomes;

namespace nShop.Inventory.Application.Handlers;

public abstract class InventoryHandler(IInventoryTenantContext tenantContext)
{
    protected Guid TenantId => tenantContext.TenantId;

    protected bool HasValidTenant => TenantId != Guid.Empty;

    protected static Task SaveAsync(
        IInventoryUnitOfWork unitOfWork,
        CancellationToken cancellationToken) =>
        unitOfWork.SaveChangesAsync(cancellationToken);

    protected static InventoryResult<T> InvalidTenant<T>() =>
        InventoryResult<T>.Failure(InventoryError.InvalidTenantContext);
}
