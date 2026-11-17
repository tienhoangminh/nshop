namespace nShop.Inventory.Application.Abstractions;

public interface IInventoryTenantContext
{
    Guid TenantId { get; }
}
