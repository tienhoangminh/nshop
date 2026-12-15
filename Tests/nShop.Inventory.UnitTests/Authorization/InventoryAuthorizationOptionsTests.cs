using nShop.Inventory.Application.Authorization;

namespace nShop.Inventory.UnitTests.Authorization;

public class InventoryAuthorizationOptionsTests
{
    [Fact]
    public void Defaults_bound_authorization_work()
    {
        var options = new InventoryAuthorizationOptions();

        Assert.Equal(TimeSpan.FromSeconds(2), options.Timeout);
        Assert.Equal(2, options.MaxAttempts);
    }

    [Fact]
    public void Values_are_settable()
    {
        var options = new InventoryAuthorizationOptions
        {
            Timeout = TimeSpan.FromMilliseconds(250),
            MaxAttempts = 4
        };

        Assert.Equal(TimeSpan.FromMilliseconds(250), options.Timeout);
        Assert.Equal(4, options.MaxAttempts);
    }
}
