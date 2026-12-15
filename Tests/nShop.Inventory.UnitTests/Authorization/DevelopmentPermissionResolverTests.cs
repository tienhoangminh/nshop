using nShop.Inventory.Application.Authorization;
using nShop.Security.Abstractions;

namespace nShop.Inventory.UnitTests.Authorization;

public class DevelopmentPermissionResolverTests
{
    private static readonly Guid TenantA = Guid.NewGuid();
    private static readonly Guid TenantB = Guid.NewGuid();
    private static readonly ActorIdentity ActorA = new(ActorKind.User, "user-a");
    private static readonly ActorIdentity ActorB = new(ActorKind.User, "user-b");

    [Fact]
    public void Authority_kind_is_development()
    {
        var resolver = new DevelopmentPermissionResolver([]);

        Assert.Equal(AuthorizationAuthorityKind.Development, resolver.AuthorityKind);
    }

    [Fact]
    public async Task Returns_only_configured_grants_for_the_exact_actor_and_tenant()
    {
        var balance = Grant(ActorA, TenantA, InventoryPermissions.BalanceRead);
        var reservation = Grant(ActorA, TenantA, InventoryPermissions.ReservationRead);
        var otherActor = Grant(ActorB, TenantA, InventoryPermissions.BalanceRead);
        var otherTenant = Grant(ActorA, TenantB, InventoryPermissions.BalanceRead);
        var resolver = new DevelopmentPermissionResolver(
            [balance, reservation, otherActor, otherTenant]);

        var resolution = await resolver.ResolveAsync(ActorA, TenantA, CancellationToken.None);

        Assert.Equal(PermissionResolutionStatus.Resolved, resolution.Status);
        Assert.Equal(2, resolution.Grants.Count);
        Assert.Contains(balance, resolution.Grants);
        Assert.Contains(reservation, resolution.Grants);
        Assert.DoesNotContain(otherActor, resolution.Grants);
        Assert.DoesNotContain(otherTenant, resolution.Grants);
    }

    [Fact]
    public async Task Multiple_tenants_remain_isolated()
    {
        var tenantAGrant = Grant(ActorA, TenantA, InventoryPermissions.BalanceRead);
        var tenantBGrant = Grant(ActorA, TenantB, InventoryPermissions.StockAdjust);
        var resolver = new DevelopmentPermissionResolver([tenantAGrant, tenantBGrant]);

        var tenantAResolution = await resolver.ResolveAsync(
            ActorA, TenantA, CancellationToken.None);
        var tenantBResolution = await resolver.ResolveAsync(
            ActorA, TenantB, CancellationToken.None);

        Assert.Same(tenantAGrant, Assert.Single(tenantAResolution.Grants));
        Assert.Same(tenantBGrant, Assert.Single(tenantBResolution.Grants));
    }

    [Fact]
    public async Task Different_actors_remain_isolated()
    {
        var actorAGrant = Grant(ActorA, TenantA, InventoryPermissions.BalanceRead);
        var actorBGrant = Grant(ActorB, TenantA, InventoryPermissions.BalanceRead);
        var resolver = new DevelopmentPermissionResolver([actorAGrant, actorBGrant]);

        var actorAResolution = await resolver.ResolveAsync(
            ActorA, TenantA, CancellationToken.None);
        var actorBResolution = await resolver.ResolveAsync(
            ActorB, TenantA, CancellationToken.None);

        Assert.Same(actorAGrant, Assert.Single(actorAResolution.Grants));
        Assert.Same(actorBGrant, Assert.Single(actorBResolution.Grants));
    }

    [Fact]
    public async Task Actor_kind_is_part_of_the_match()
    {
        var subject = "shared-subject";
        var userGrant = Grant(
            new ActorIdentity(ActorKind.User, subject),
            TenantA,
            InventoryPermissions.BalanceRead);
        var service = new ActorIdentity(ActorKind.Service, subject);
        var resolver = new DevelopmentPermissionResolver([userGrant]);

        var resolution = await resolver.ResolveAsync(service, TenantA, CancellationToken.None);

        Assert.Empty(resolution.Grants);
    }

    [Fact]
    public async Task Valid_empty_grant_set_is_resolved()
    {
        var resolver = new DevelopmentPermissionResolver([]);

        var resolution = await resolver.ResolveAsync(ActorA, TenantA, CancellationToken.None);

        Assert.Equal(PermissionResolutionStatus.Resolved, resolution.Status);
        Assert.Empty(resolution.Grants);
    }

    [Fact]
    public async Task Null_configuration_yields_no_grants()
    {
        var resolver = new DevelopmentPermissionResolver(null);

        var resolution = await resolver.ResolveAsync(ActorA, TenantA, CancellationToken.None);

        Assert.Equal(PermissionResolutionStatus.Resolved, resolution.Status);
        Assert.Empty(resolution.Grants);
    }

    [Fact]
    public async Task No_grants_are_added_for_unknown_actor_or_tenant()
    {
        var resolver = new DevelopmentPermissionResolver(
            [Grant(ActorA, TenantA, InventoryPermissions.BalanceRead)]);

        var unknownActor = await resolver.ResolveAsync(
            new ActorIdentity(ActorKind.User, "unknown"),
            TenantA,
            CancellationToken.None);
        var unknownTenant = await resolver.ResolveAsync(
            ActorA,
            Guid.NewGuid(),
            CancellationToken.None);

        Assert.Empty(unknownActor.Grants);
        Assert.Empty(unknownTenant.Grants);
    }

    [Fact]
    public async Task Resolver_does_not_manufacture_permissions_from_lookup_inputs()
    {
        var permissionLookingActor = new ActorIdentity(
            ActorKind.User,
            InventoryPermissions.BalanceRead);
        var resolver = new DevelopmentPermissionResolver([]);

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
            new DevelopmentPermissionResolver(
                [new InventoryGrant(ActorA, TenantA, "*")]));
    }

    [Fact]
    public void Null_grant_entries_are_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            new DevelopmentPermissionResolver(new InventoryGrant[] { null! }));
    }

    [Fact]
    public async Task Null_actor_is_invalid()
    {
        var resolver = new DevelopmentPermissionResolver(
            [Grant(ActorA, TenantA, InventoryPermissions.BalanceRead)]);

        var resolution = await resolver.ResolveAsync(null!, TenantA, CancellationToken.None);

        Assert.Equal(PermissionResolutionStatus.Invalid, resolution.Status);
        Assert.Empty(resolution.Grants);
    }

    [Fact]
    public async Task Empty_tenant_is_invalid()
    {
        var resolver = new DevelopmentPermissionResolver(
            [Grant(ActorA, TenantA, InventoryPermissions.BalanceRead)]);

        var resolution = await resolver.ResolveAsync(
            ActorA, Guid.Empty, CancellationToken.None);

        Assert.Equal(PermissionResolutionStatus.Invalid, resolution.Status);
        Assert.Empty(resolution.Grants);
    }

    [Fact]
    public async Task Configured_permission_is_required_end_to_end()
    {
        var resolver = new DevelopmentPermissionResolver(
            [Grant(ActorA, TenantA, InventoryPermissions.BalanceRead)]);
        var authorizer = new InventoryAuthorizer(
            resolver,
            new InventoryAuthorizationOptions());

        var allowed = await authorizer.AuthorizeAsync(
            new TenantExecutionContext(TenantA, ActorA),
            InventoryPermissions.BalanceRead);
        var denied = await authorizer.AuthorizeAsync(
            new TenantExecutionContext(TenantA, ActorA),
            InventoryPermissions.ReservationRead);

        Assert.Equal(AuthorizationOutcome.Allowed, allowed.Outcome);
        Assert.Equal(AuthorizationOutcome.Denied, denied.Outcome);
    }

    [Fact]
    public async Task Cancellation_is_observed()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var resolver = new DevelopmentPermissionResolver([]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            resolver.ResolveAsync(ActorA, TenantA, cancellation.Token));
    }

    [Fact]
    public async Task Source_grants_are_snapshotted()
    {
        var original = Grant(ActorA, TenantA, InventoryPermissions.BalanceRead);
        var later = Grant(ActorA, TenantA, InventoryPermissions.ReservationRead);
        var source = new List<InventoryGrant> { original };
        var resolver = new DevelopmentPermissionResolver(source);

        source.Add(later);

        var resolution = await resolver.ResolveAsync(ActorA, TenantA, CancellationToken.None);

        Assert.Same(original, Assert.Single(resolution.Grants));
    }

    private static InventoryGrant Grant(
        ActorIdentity actor,
        Guid tenantId,
        string permission) =>
        new(actor, tenantId, permission);
}
