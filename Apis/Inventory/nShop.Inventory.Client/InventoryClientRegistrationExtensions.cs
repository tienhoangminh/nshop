using Microsoft.Extensions.DependencyInjection;
using nShop.Inventory.Api;

namespace nShop.Inventory.Client;

public static class InventoryClientRegistrationExtensions
{
    public static IServiceCollection RegisterInventoryClient(
        this IServiceCollection services,
        string address)
    {
        services.AddHttpContextAccessor();
        services.AddTransient<InventoryBearerTokenInterceptor>();
        services.AddGrpcClient<InventoryService.InventoryServiceClient>(options =>
        {
            options.Address = new Uri(address);
        })
            .AddServiceDiscovery()
            .AddInterceptor<InventoryBearerTokenInterceptor>();

        return services;
    }
}
