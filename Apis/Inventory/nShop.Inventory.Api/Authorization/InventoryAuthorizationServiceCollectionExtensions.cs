using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using nShop.Inventory.Application.Authorization;

namespace nShop.Inventory.Api.Authorization;

public static class InventoryAuthorizationServiceCollectionExtensions
{
    public static IServiceCollection AddInventoryAuthorization(
        this IServiceCollection services,
        IHostEnvironment hostEnvironment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(hostEnvironment);

        var environment = AuthorizationEnvironmentMapper.Map(hostEnvironment);

        if (environment == AuthorizationEnvironment.Development)
        {
            services.AddSingleton<IPermissionResolver>(
                new DevelopmentPermissionResolver(Array.Empty<InventoryGrant>()));
        }

        services.AddHostedService<InventoryAuthorizationStartupValidator>();
        return services;
    }
}
