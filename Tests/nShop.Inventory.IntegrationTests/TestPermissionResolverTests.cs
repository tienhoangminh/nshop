using nShop.Inventory.Application.Authorization;
using nShop.Security.Abstractions;

namespace nShop.Inventory.IntegrationTests;

public sealed class TestPermissionResolverTests
{
    private static readonly Guid TenantA = Guid.NewGuid();
    private static readonly Guid TenantB = Guid.NewGuid();
    private static readonly ActorIdentity ActorA = new(ActorKind.User, "user-a");
    private static readonly ActorIdentity ActorB = new(ActorKind.User, "user-b");

    [Fact]
    public void Authority_kind_is_test()
    {
        var resolver = new TestPermissionResolver([]);

        Assert.Equal(AuthorizationAuthorityKind.Test, resolver.AuthorityKind);
    }

    [Fact]
    public async Task Matches_exact_actor_and_tenant()
    {
        var expected = Grant(ActorA, TenantA, InventoryPermissions.BalanceRead);
        var resolver = new TestPermissionResolver([expected]);

        var resolution = await resolver.ResolveAsync(ActorA, TenantA, CancellationToken.None);

        Assert.Equal(PermissionResolutionStatus.Resolved, resolution.Status);
        Assert.Same(expected, Assert.Single(resolution.Grants));
    }

    [Fact]
    public async Task Tenants_are_isolated()
    {
        var tenantAGrant = Grant(ActorA, TenantA, InventoryPermissions.BalanceRead);
        var tenantBGrant = Grant(ActorA, TenantB, InventoryPermissions.StockAdjust);
        var resolver = new TestPermissionResolver([tenantAGrant, tenantBGrant]);

        var tenantAResolution = await resolver.ResolveAsync(
            ActorA, TenantA, CancellationToken.None);
        var tenantBResolution = await resolver.ResolveAsync(
            ActorA, TenantB, CancellationToken.None);

        Assert.Same(tenantAGrant, Assert.Single(tenantAResolution.Grants));
        Assert.Same(tenantBGrant, Assert.Single(tenantBResolution.Grants));
    }

    [Fact]
    public async Task Actors_are_isolated()
    {
        var actorAGrant = Grant(ActorA, TenantA, InventoryPermissions.BalanceRead);
        var actorBGrant = Grant(ActorB, TenantA, InventoryPermissions.BalanceRead);
        var resolver = new TestPermissionResolver([actorAGrant, actorBGrant]);

        var actorAResolution = await resolver.ResolveAsync(
            ActorA, TenantA, CancellationToken.None);
        var actorBResolution = await resolver.ResolveAsync(
            ActorB, TenantA, CancellationToken.None);

        Assert.Same(actorAGrant, Assert.Single(actorAResolution.Grants));
        Assert.Same(actorBGrant, Assert.Single(actorBResolution.Grants));
    }

    [Fact]
    public async Task Actor_kind_is_isolated()
    {
        var subject = "shared-subject";
        var userGrant = Grant(
            new ActorIdentity(ActorKind.User, subject),
            TenantA,
            InventoryPermissions.BalanceRead);
        var resolver = new TestPermissionResolver([userGrant]);
        var service = new ActorIdentity(ActorKind.Service, subject);

        var resolution = await resolver.ResolveAsync(service, TenantA, CancellationToken.None);

        Assert.Empty(resolution.Grants);
    }

    [Fact]
    public async Task No_matching_grants_yield_resolved_empty()
    {
        var resolver = new TestPermissionResolver([]);

        var resolution = await resolver.ResolveAsync(ActorA, TenantA, CancellationToken.None);

        Assert.Equal(PermissionResolutionStatus.Resolved, resolution.Status);
        Assert.Empty(resolution.Grants);
    }

    [Fact]
    public async Task Resolver_does_not_synthesize_grants_from_lookup_inputs()
    {
        var permissionLookingActor = new ActorIdentity(
            ActorKind.User,
            InventoryPermissions.BalanceRead);
        var resolver = new TestPermissionResolver([]);

        var resolution = await resolver.ResolveAsync(
            permissionLookingActor,
            TenantA,
            CancellationToken.None);

        Assert.Equal(PermissionResolutionStatus.Resolved, resolution.Status);
        Assert.Empty(resolution.Grants);
    }

    [Fact]
    public void Wildcard_permissions_are_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            new TestPermissionResolver(
                [new InventoryGrant(ActorA, TenantA, "*")]));
    }

    [Fact]
    public void Null_grant_entries_are_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            new TestPermissionResolver(new InventoryGrant[] { null! }));
    }

    [Fact]
    public void Null_configuration_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new TestPermissionResolver(null!));
    }

    [Fact]
    public async Task Invalid_lookup_input_is_invalid()
    {
        var resolver = new TestPermissionResolver(
            [Grant(ActorA, TenantA, InventoryPermissions.BalanceRead)]);

        var nullActor = await resolver.ResolveAsync(
            null!, TenantA, CancellationToken.None);
        var emptyTenant = await resolver.ResolveAsync(
            ActorA, Guid.Empty, CancellationToken.None);

        Assert.Equal(PermissionResolutionStatus.Invalid, nullActor.Status);
        Assert.Equal(PermissionResolutionStatus.Invalid, emptyTenant.Status);
    }

    [Fact]
    public async Task Cancellation_is_observed()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var resolver = new TestPermissionResolver([]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            resolver.ResolveAsync(ActorA, TenantA, cancellation.Token));
    }

    private static InventoryGrant Grant(
        ActorIdentity actor,
        Guid tenantId,
        string permission) =>
        new(actor, tenantId, permission);
}
