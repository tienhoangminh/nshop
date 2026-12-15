using nShop.Inventory.Application.Authorization;

namespace nShop.Inventory.UnitTests.Authorization;

public class AuthorizationAuthorityPolicyTests
{
    [Theory]
    [InlineData(AuthorizationEnvironment.Development, AuthorizationAuthorityKind.Development)]
    [InlineData(AuthorizationEnvironment.IntegrationTest, AuthorizationAuthorityKind.Test)]
    [InlineData(AuthorizationEnvironment.Production, AuthorizationAuthorityKind.Trusted)]
    [InlineData(AuthorizationEnvironment.Other, AuthorizationAuthorityKind.Trusted)]
    public void Accepted_environment_and_authority_are_accepted(
        AuthorizationEnvironment environment,
        AuthorizationAuthorityKind authority)
    {
        Assert.True(AuthorizationAuthorityPolicy.IsAccepted(environment, authority));
    }

    [Theory]
    [MemberData(nameof(RejectedCombinations))]
    public void Mismatched_environment_and_authority_are_rejected(
        AuthorizationEnvironment environment,
        AuthorizationAuthorityKind authority)
    {
        Assert.False(AuthorizationAuthorityPolicy.IsAccepted(environment, authority));
    }

    [Fact]
    public void Trusted_is_rejected_for_development()
    {
        Assert.False(AuthorizationAuthorityPolicy.IsAccepted(
            AuthorizationEnvironment.Development,
            AuthorizationAuthorityKind.Trusted));
    }

    [Fact]
    public void Trusted_is_rejected_for_integration_test()
    {
        Assert.False(AuthorizationAuthorityPolicy.IsAccepted(
            AuthorizationEnvironment.IntegrationTest,
            AuthorizationAuthorityKind.Trusted));
    }

    [Fact]
    public void Unknown_environment_fails_closed()
    {
        var unknown = (AuthorizationEnvironment)int.MaxValue;

        Assert.False(AuthorizationAuthorityPolicy.IsAccepted(
            unknown, AuthorizationAuthorityKind.Development));
        Assert.False(AuthorizationAuthorityPolicy.IsAccepted(
            unknown, AuthorizationAuthorityKind.Test));
        Assert.False(AuthorizationAuthorityPolicy.IsAccepted(
            unknown, AuthorizationAuthorityKind.Trusted));
    }

    [Fact]
    public void Unknown_authority_fails_closed()
    {
        var unknown = (AuthorizationAuthorityKind)int.MaxValue;

        Assert.False(AuthorizationAuthorityPolicy.IsAccepted(
            AuthorizationEnvironment.Production, unknown));
    }

    public static IEnumerable<object[]> RejectedCombinations()
    {
        var accepted = new HashSet<(AuthorizationEnvironment, AuthorizationAuthorityKind)>
        {
            (AuthorizationEnvironment.Development, AuthorizationAuthorityKind.Development),
            (AuthorizationEnvironment.IntegrationTest, AuthorizationAuthorityKind.Test),
            (AuthorizationEnvironment.Production, AuthorizationAuthorityKind.Trusted),
            (AuthorizationEnvironment.Other, AuthorizationAuthorityKind.Trusted)
        };

        foreach (var environment in Enum.GetValues<AuthorizationEnvironment>())
        {
            foreach (var authority in Enum.GetValues<AuthorizationAuthorityKind>())
            {
                if (!accepted.Contains((environment, authority)))
                {
                    yield return [environment, authority];
                }
            }
        }
    }
}
