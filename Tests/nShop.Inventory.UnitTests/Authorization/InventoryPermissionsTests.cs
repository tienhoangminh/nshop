using nShop.Inventory.Application.Authorization;

namespace nShop.Inventory.UnitTests.Authorization;

public class InventoryPermissionsTests
{
    private static readonly string[] ExpectedPermissions =
    [
        "inventory.balance.read",
        "inventory.reservation.read",
        "inventory.reservation.reserve",
        "inventory.reservation.release",
        "inventory.reservation.fulfill",
        "inventory.stock.receive",
        "inventory.stock.adjust",
        "inventory.stock.return",
        "inventory.stock.transfer"
    ];

    [Fact]
    public void Catalog_contains_exactly_the_nine_approved_permissions()
    {
        Assert.Equal(ExpectedPermissions, InventoryPermissions.All);
    }

    [Fact]
    public void Catalog_has_no_duplicates_wildcards_or_roles()
    {
        Assert.Equal(9, InventoryPermissions.All.Count);
        Assert.Equal(
            InventoryPermissions.All.Count,
            InventoryPermissions.All.Distinct(StringComparer.Ordinal).Count());
        Assert.All(InventoryPermissions.All, permission =>
        {
            Assert.DoesNotContain("*", permission);
            Assert.DoesNotContain("role", permission, StringComparison.OrdinalIgnoreCase);
        });
    }

    [Fact]
    public void Catalog_identifiers_are_lowercase_dotted_segments()
    {
        Assert.All(
            InventoryPermissions.All,
            permission => Assert.Matches("^[a-z]+(\\.[a-z]+)+$", permission));
    }

    [Fact]
    public void IsDefined_uses_exact_ordinal_values()
    {
        Assert.True(InventoryPermissions.IsDefined(InventoryPermissions.BalanceRead));
        Assert.False(InventoryPermissions.IsDefined("INVENTORY.BALANCE.READ"));
        Assert.False(InventoryPermissions.IsDefined("inventory.*"));
        Assert.False(InventoryPermissions.IsDefined(""));
    }
}
