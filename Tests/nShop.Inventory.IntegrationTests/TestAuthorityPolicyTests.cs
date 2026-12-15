using nShop.Inventory.Application.Authorization;

namespace nShop.Inventory.IntegrationTests;

public sealed class TestAuthorityPolicyTests
{
    [Fact]
    public void Test_authority_is_accepted_for_integration_test()
    {
        Assert.True(AuthorizationAuthorityPolicy.IsAccepted(
            AuthorizationEnvironment.IntegrationTest,
            AuthorizationAuthorityKind.Test));
    }

    [Theory]
    [InlineData(AuthorizationEnvironment.Development)]
    [InlineData(AuthorizationEnvironment.Production)]
    [InlineData(AuthorizationEnvironment.Other)]
    public void Test_authority_is_rejected_outside_integration_test(
        AuthorizationEnvironment environment)
    {
        Assert.False(AuthorizationAuthorityPolicy.IsAccepted(
            environment,
            AuthorizationAuthorityKind.Test));
    }

    [Fact]
    public void Test_resolver_authority_is_accepted_only_for_integration_test()
    {
        var resolver = new TestPermissionResolver([]);

        Assert.Equal(AuthorizationAuthorityKind.Test, resolver.AuthorityKind);
        Assert.True(AuthorizationAuthorityPolicy.IsAccepted(
            AuthorizationEnvironment.IntegrationTest,
            resolver.AuthorityKind));
        Assert.False(AuthorizationAuthorityPolicy.IsAccepted(
            AuthorizationEnvironment.Development,
            resolver.AuthorityKind));
        Assert.False(AuthorizationAuthorityPolicy.IsAccepted(
            AuthorizationEnvironment.Production,
            resolver.AuthorityKind));
        Assert.False(AuthorizationAuthorityPolicy.IsAccepted(
            AuthorizationEnvironment.Other,
            resolver.AuthorityKind));
    }
}
