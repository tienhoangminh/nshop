using nShop.Inventory.Application.Outcomes;

namespace nShop.Inventory.Application.Authorization;

public sealed class InventoryAuthorizationException : Exception
{
    public InventoryAuthorizationException(InventoryError error)
        : base(error.ToString())
    {
        Error = error;
    }

    public InventoryAuthorizationException(InventoryError error, Exception innerException)
        : base(error.ToString(), innerException)
    {
        Error = error;
    }

    public InventoryError Error { get; }
}
