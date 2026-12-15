using nShop.Inventory.Application.Authorization;
using nShop.Security.Abstractions;

namespace nShop.Inventory.UnitTests.Authorization;

public class PermissionResolutionTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly ActorIdentity UserActor = new(ActorKind.User, "user-1");

    [Fact]
    public void Resolved_preserves_grants_and_status()
    {
        var grant = new InventoryGrant(UserActor, TenantId, InventoryPermissions.BalanceRead);

        var resolution = PermissionResolution.Resolved([grant]);

        Assert.Equal(PermissionResolutionStatus.Resolved, resolution.Status);
        Assert.True(resolution.IsResolved);
        Assert.Same(grant, Assert.Single(resolution.Grants));
    }

    [Fact]
    public void Resolved_allows_an_empty_grant_set()
    {
        var resolution = PermissionResolution.Resolved(Array.Empty<InventoryGrant>());

        Assert.Equal(PermissionResolutionStatus.Resolved, resolution.Status);
        Assert.True(resolution.IsResolved);
        Assert.Empty(resolution.Grants);
    }

    [Fact]
    public void Resolved_copies_the_source_sequence()
    {
        var grant = new InventoryGrant(UserActor, TenantId, InventoryPermissions.BalanceRead);
        var otherGrant = new InventoryGrant(
            UserActor,
            TenantId,
            InventoryPermissions.ReservationRead);
        var source = new List<InventoryGrant> { grant };

        var resolution = PermissionResolution.Resolved(source);
        source.Add(otherGrant);

        Assert.Same(grant, Assert.Single(resolution.Grants));
    }

    [Fact]
    public void Resolved_grants_are_read_only()
    {
        var grant = new InventoryGrant(UserActor, TenantId, InventoryPermissions.BalanceRead);

        var resolution = PermissionResolution.Resolved([grant]);
        var mutableView = Assert.IsAssignableFrom<IList<InventoryGrant>>(resolution.Grants);

        Assert.Throws<NotSupportedException>(() => mutableView.Add(grant));
    }

    [Fact]
    public void Resolved_rejects_null_grants()
    {
        Assert.Throws<ArgumentNullException>(() =>
            PermissionResolution.Resolved(null!));
    }

    [Fact]
    public void Resolved_rejects_null_entries()
    {
        Assert.Throws<ArgumentException>(() =>
            PermissionResolution.Resolved(new InventoryGrant[] { null! }));
    }

    [Fact]
    public void Transient_failure_is_unavailable_with_no_grants()
    {
        var resolution = PermissionResolution.TransientFailure();

        Assert.Equal(PermissionResolutionStatus.UnavailableTransient, resolution.Status);
        Assert.False(resolution.IsResolved);
        Assert.Empty(resolution.Grants);
    }

    [Fact]
    public void Permanent_failure_is_unavailable_with_no_grants()
    {
        var resolution = PermissionResolution.PermanentFailure();

        Assert.Equal(PermissionResolutionStatus.UnavailablePermanent, resolution.Status);
        Assert.False(resolution.IsResolved);
        Assert.Empty(resolution.Grants);
    }

    [Fact]
    public void Invalid_resolution_is_unavailable_with_no_grants()
    {
        var resolution = PermissionResolution.Invalid();

        Assert.Equal(PermissionResolutionStatus.Invalid, resolution.Status);
        Assert.False(resolution.IsResolved);
        Assert.Empty(resolution.Grants);
    }
}
