using Microsoft.Extensions.DependencyInjection;
using nShop.Inventory.Application.Authorization;

namespace nShop.Inventory.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddSingleton(new InventoryAuthorizationOptions());
        services.AddScoped<IInventoryAuthorizer, InventoryAuthorizer>();
        services.AddMediatR(configuration =>
        {
            configuration.RegisterServicesFromAssembly(typeof(DependencyInjection).Assembly);
            configuration.AddOpenBehavior(typeof(AuthorizationBehavior<,>));
        });

        return services;
    }
}
