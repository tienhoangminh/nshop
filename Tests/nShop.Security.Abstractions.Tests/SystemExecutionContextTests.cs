using nShop.Security.Abstractions;

namespace nShop.Security.Abstractions.Tests;

public class SystemExecutionContextTests
{
    [Fact]
    public void Valid_system_actor_is_accepted()
    {
        var context = new SystemExecutionContext(
            new ActorIdentity(ActorKind.System, "maintenance-job"));

        Assert.Equal(ActorKind.System, context.Actor.Kind);
    }

    [Fact]
    public void Null_actor_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new SystemExecutionContext(null!));
    }

    [Fact]
    public void User_actor_is_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            new SystemExecutionContext(
                new ActorIdentity(ActorKind.User, "user-1")));
    }

    [Fact]
    public void Service_actor_is_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            new SystemExecutionContext(
                new ActorIdentity(ActorKind.Service, "catalog-api")));
    }

    [Fact]
    public void Equal_system_context_instances_compare_equal()
    {
        var first = new SystemExecutionContext(
            new ActorIdentity(ActorKind.System, "maintenance-job"));
        var second = new SystemExecutionContext(
            new ActorIdentity(ActorKind.System, "maintenance-job"));

        Assert.Equal(first, second);
    }

    [Fact]
    public void With_expression_preserves_valid_invariants()
    {
        var original = new SystemExecutionContext(
            new ActorIdentity(ActorKind.System, "maintenance-job"));

        var copy = original with { };

        Assert.Equal(original, copy);
        Assert.Equal(ActorKind.System, copy.Actor.Kind);
    }
}
