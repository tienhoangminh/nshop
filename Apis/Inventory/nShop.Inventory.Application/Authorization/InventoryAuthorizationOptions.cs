namespace nShop.Inventory.Application.Authorization;

public sealed class InventoryAuthorizationOptions
{
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(2);
    public int MaxAttempts { get; set; } = 2;
}
