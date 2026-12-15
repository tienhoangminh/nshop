namespace nShop.Inventory.Application.Authorization;

public enum AuthorizationOutcome
{
    Allowed,
    Denied,
    Unavailable,
    InvalidContext
}
