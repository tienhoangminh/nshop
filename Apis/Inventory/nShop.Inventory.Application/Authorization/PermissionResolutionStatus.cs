namespace nShop.Inventory.Application.Authorization;

public enum PermissionResolutionStatus
{
    Resolved,
    UnavailableTransient,
    UnavailablePermanent,
    Invalid
}
