using nShop.Security.Abstractions;

namespace nShop.Security.Abstractions.Tests;

public class ActorIdentityTests
{
    [Theory]
    [InlineData(ActorKind.User)]
    [InlineData(ActorKind.Service)]
    [InlineData(ActorKind.System)]
    public void Valid_actor_identity_is_created(ActorKind kind)
    {
        var identity = new ActorIdentity(kind, "subject");

        Assert.Equal(kind, identity.Kind);
        Assert.Equal("subject", identity.Subject);
    }

    [Fact]
    public void Null_subject_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() =>
            new ActorIdentity(ActorKind.User, null!));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    public void Empty_or_whitespace_subject_is_rejected(string subject)
    {
        Assert.Throws<ArgumentException>(() =>
            new ActorIdentity(ActorKind.User, subject));
    }

    [Fact]
    public void Undefined_actor_kind_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new ActorIdentity((ActorKind)999, "subject"));
    }

    [Fact]
    public void Equal_actor_identity_instances_compare_equal()
    {
        var first = new ActorIdentity(ActorKind.User, "subject");
        var second = new ActorIdentity(ActorKind.User, "subject");

        Assert.Equal(first, second);
    }

    [Fact]
    public void Different_actor_identity_instances_compare_unequal()
    {
        var first = new ActorIdentity(ActorKind.User, "subject-a");
        var second = new ActorIdentity(ActorKind.User, "subject-b");

        Assert.NotEqual(first, second);
    }
}
