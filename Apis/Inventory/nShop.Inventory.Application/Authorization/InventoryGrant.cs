using nShop.Security.Abstractions;

namespace nShop.Inventory.Application.Authorization;

public sealed record InventoryGrant
{
    public InventoryGrant(ActorIdentity actor, Guid tenantId, string permission)
    {
        ArgumentNullException.ThrowIfNull(actor);

        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("Grant tenant ID must not be empty.", nameof(tenantId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(permission);

        if (!InventoryPermissions.IsDefined(permission))
        {
            throw new ArgumentException(
                "Grant permission is not a defined inventory permission.",
                nameof(permission));
        }

        Actor = actor;
        TenantId = tenantId;
        Permission = permission;
    }

    public ActorIdentity Actor { get; }
    public Guid TenantId { get; }
    public string Permission { get; }
}
