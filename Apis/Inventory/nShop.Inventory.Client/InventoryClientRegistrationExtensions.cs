using Microsoft.Extensions.DependencyInjection;
using nShop.Inventory.Api;

namespace nShop.Inventory.Client;

public static class InventoryClientRegistrationExtensions
{
    /// <summary>
    /// Registers a credential-neutral typed Inventory gRPC client.
    /// The client does not forward ambient HTTP credentials (for example, the inbound
    /// <c>Authorization</c> header). Callers that require authentication must explicitly supply
    /// authorization metadata on each call, and background or system callers must not synthesize
    /// or reuse an end-user token.
    /// </summary>
    public static IServiceCollection RegisterInventoryClient(
        this IServiceCollection services,
        string address)
    {
        services.AddGrpcClient<InventoryService.InventoryServiceClient>(options =>
        {
            options.Address = new Uri(address);
        })
            .AddServiceDiscovery();

        return services;
    }
}
