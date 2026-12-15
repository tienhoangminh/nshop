using nShop.Inventory.Application.Authorization;
using nShop.Security.Abstractions;

namespace nShop.Inventory.UnitTests.Authorization;

public class InventoryGrantTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly ActorIdentity UserActor = new(ActorKind.User, "user-1");

    [Fact]
    public void Valid_grant_preserves_the_complete_binding()
    {
        var grant = new InventoryGrant(UserActor, TenantId, InventoryPermissions.BalanceRead);

        Assert.Equal(UserActor, grant.Actor);
        Assert.Equal(TenantId, grant.TenantId);
        Assert.Equal(InventoryPermissions.BalanceRead, grant.Permission);
    }

    [Fact]
    public void Null_actor_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new InventoryGrant(null!, TenantId, InventoryPermissions.BalanceRead));
    }

    [Fact]
    public void Empty_tenant_is_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            new InventoryGrant(UserActor, Guid.Empty, InventoryPermissions.BalanceRead));
    }

    [Fact]
    public void Null_permission_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new InventoryGrant(UserActor, TenantId, null!));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Empty_or_whitespace_permission_is_rejected(string permission)
    {
        Assert.Throws<ArgumentException>(() =>
            new InventoryGrant(UserActor, TenantId, permission));
    }

    [Fact]
    public void Unknown_permission_is_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            new InventoryGrant(UserActor, TenantId, "inventory.stock.unknown"));
    }

    [Fact]
    public void Grants_with_the_same_binding_are_equal()
    {
        var first = new InventoryGrant(UserActor, TenantId, InventoryPermissions.BalanceRead);
        var second = new InventoryGrant(UserActor, TenantId, InventoryPermissions.BalanceRead);

        Assert.Equal(first, second);
    }

    [Fact]
    public void Grants_with_different_actor_tenant_or_permission_are_not_equal()
    {
        var grant = new InventoryGrant(UserActor, TenantId, InventoryPermissions.BalanceRead);

        var differentActor = new InventoryGrant(
            new ActorIdentity(ActorKind.User, "user-2"),
            TenantId,
            InventoryPermissions.BalanceRead);
        var differentTenant = new InventoryGrant(
            UserActor,
            Guid.NewGuid(),
            InventoryPermissions.BalanceRead);
        var differentPermission = new InventoryGrant(
            UserActor,
            TenantId,
            InventoryPermissions.ReservationRead);

        Assert.NotEqual(grant, differentActor);
        Assert.NotEqual(grant, differentTenant);
        Assert.NotEqual(grant, differentPermission);
    }

    [Fact]
    public void Grant_properties_are_immutable()
    {
        Assert.All(
            typeof(InventoryGrant).GetProperties(),
            property => Assert.False(property.SetMethod?.IsPublic == true));
    }
}
