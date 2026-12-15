extern alias InventoryClient;

using Microsoft.Extensions.DependencyInjection;
using InventoryClient::nShop.Inventory.Client;

namespace nShop.Inventory.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class InventoryClientIntegrationTests
{
    [Fact]
    public void ClientRegistrationProvidesGeneratedServiceClient()
    {
        var services = new ServiceCollection();
        services.RegisterInventoryClient("http://inventory-api");
        using var provider = services.BuildServiceProvider();

        var clientType = services
            .Select(descriptor => descriptor.ServiceType)
            .FirstOrDefault(type => type.Name == "InventoryServiceClient");

        Assert.NotNull(clientType);
        Assert.NotNull(provider.GetRequiredService(clientType));
    }
}
