using Microsoft.Extensions.Hosting;
using nShop.Inventory.Application.Authorization;

namespace nShop.Inventory.Api.Authorization;

public static class AuthorizationEnvironmentMapper
{
    public static AuthorizationEnvironment Map(IHostEnvironment hostEnvironment)
    {
        ArgumentNullException.ThrowIfNull(hostEnvironment);
        return Map(hostEnvironment.EnvironmentName);
    }

    public static AuthorizationEnvironment Map(string environmentName)
    {
        if (string.IsNullOrWhiteSpace(environmentName))
        {
            throw new InvalidOperationException("Host environment name must be configured.");
        }

        if (environmentName == Environments.Development)
        {
            return AuthorizationEnvironment.Development;
        }

        if (environmentName == "IntegrationTest")
        {
            return AuthorizationEnvironment.IntegrationTest;
        }

        if (environmentName == Environments.Production)
        {
            return AuthorizationEnvironment.Production;
        }

        if (environmentName == Environments.Staging)
        {
            return AuthorizationEnvironment.Other;
        }

        throw new InvalidOperationException(
            $"Host environment '{environmentName}' is not supported for inventory authorization.");
    }
}
