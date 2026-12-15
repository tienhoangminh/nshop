using nShop.Inventory.Application.Authorization;

namespace nShop.Inventory.UnitTests.Authorization;

public class AuthorizationDecisionTests
{
    [Fact]
    public void Allowed_decision_preserves_the_permission()
    {
        var decision = AuthorizationDecision.Allowed(InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Allowed, decision.Outcome);
        Assert.Equal(InventoryPermissions.BalanceRead, decision.Permission);
        Assert.True(decision.IsAllowed);
    }

    [Fact]
    public void Denied_decision_is_not_allowed()
    {
        var decision = AuthorizationDecision.Denied(InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Denied, decision.Outcome);
        Assert.Equal(InventoryPermissions.BalanceRead, decision.Permission);
        Assert.False(decision.IsAllowed);
    }

    [Fact]
    public void Unavailable_decision_is_not_allowed()
    {
        var decision = AuthorizationDecision.Unavailable(InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.Unavailable, decision.Outcome);
        Assert.False(decision.IsAllowed);
    }

    [Fact]
    public void Invalid_context_decision_is_not_allowed()
    {
        var decision = AuthorizationDecision.InvalidContext(InventoryPermissions.BalanceRead);

        Assert.Equal(AuthorizationOutcome.InvalidContext, decision.Outcome);
        Assert.False(decision.IsAllowed);
    }

    [Fact]
    public void Null_permission_is_rejected()
    {
        Assert.Throws<ArgumentNullException>(() =>
            AuthorizationDecision.Allowed(null!));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Empty_or_whitespace_permission_is_rejected(string permission)
    {
        Assert.Throws<ArgumentException>(() =>
            AuthorizationDecision.Denied(permission));
    }
}
