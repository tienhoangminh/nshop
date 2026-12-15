namespace nShop.Inventory.Application.Authorization;

public static class AuthorizationAuthorityPolicy
{
    public static bool IsAccepted(
        AuthorizationEnvironment environment,
        AuthorizationAuthorityKind authority)
    {
        if (!Enum.IsDefined(environment) || !Enum.IsDefined(authority))
        {
            return false;
        }

        return environment switch
        {
            AuthorizationEnvironment.Development =>
                authority == AuthorizationAuthorityKind.Development,
            AuthorizationEnvironment.IntegrationTest =>
                authority == AuthorizationAuthorityKind.Test,
            AuthorizationEnvironment.Production =>
                authority == AuthorizationAuthorityKind.Trusted,
            AuthorizationEnvironment.Other =>
                authority == AuthorizationAuthorityKind.Trusted,
            _ => false
        };
    }
}
