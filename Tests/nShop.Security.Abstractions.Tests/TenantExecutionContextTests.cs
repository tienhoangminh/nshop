using nShop.Security.Abstractions;

namespace nShop.Security.Abstractions.Tests;

public class TenantExecutionContextTests
{
    [Fact]
    public void Valid_user_actor_is_accepted()
    {
        var context = new TenantExecutionContext(
            Guid.NewGuid(),
            new ActorIdentity(ActorKind.User, "user-1"));

        Assert.Equal(ActorKind.User, context.Actor.Kind);
    }

    [Fact]
    public void Valid_service_actor_is_accepted()
    {
        var context = new TenantExecutionContext(
            Guid.NewGuid(),
            new ActorIdentity(ActorKind.Service, "catalog-api"));

        Assert.Equal(ActorKind.Service, context.Actor.Kind);
    }

    [Fact]
    public void Empty_tenant_id_is_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            new TenantExecutionContext(
                Guid.Empty,
                new ActorIdentity(ActorKind.User, "user-1")));
    }

    [Fact]
    public void Null_actor_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new TenantExecutionContext(Guid.NewGuid(), null!));
    }

    [Fact]
    public void System_actor_is_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            new TenantExecutionContext(
                Guid.NewGuid(),
                new ActorIdentity(ActorKind.System, "maintenance-job")));
    }

    [Fact]
    public void Equal_tenant_context_instances_compare_equal()
    {
        var tenantId = Guid.NewGuid();
        var first = new TenantExecutionContext(
            tenantId,
            new ActorIdentity(ActorKind.User, "user-1"));
        var second = new TenantExecutionContext(
            tenantId,
            new ActorIdentity(ActorKind.User, "user-1"));

        Assert.Equal(first, second);
    }

    [Fact]
    public void Different_tenant_context_instances_compare_unequal()
    {
        var first = new TenantExecutionContext(
            Guid.NewGuid(),
            new ActorIdentity(ActorKind.User, "user-1"));
        var second = new TenantExecutionContext(
            Guid.NewGuid(),
            new ActorIdentity(ActorKind.User, "user-1"));

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void With_expression_preserves_valid_invariants()
    {
        var original = new TenantExecutionContext(
            Guid.NewGuid(),
            new ActorIdentity(ActorKind.Service, "inventory-api"));

        var copy = original with { };

        Assert.Equal(original, copy);
        Assert.NotEqual(Guid.Empty, copy.TenantId);
        Assert.Equal(ActorKind.Service, copy.Actor.Kind);
    }
}
