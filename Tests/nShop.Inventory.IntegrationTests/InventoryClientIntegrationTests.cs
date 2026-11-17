using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using nShop.Inventory.Api;
using nShop.Inventory.Client;

namespace nShop.Inventory.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class InventoryClientIntegrationTests(PostgreSqlFixture fixture)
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

    [Fact]
    public async Task ClientInterceptorForwardsBearerTokenIntoGrpcTenantContext()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var apiTests = new InventoryGrpcTests(fixture);
        using var factory = apiTests.CreateFactory();
        using var channel = InventoryGrpcTests.CreateChannel(factory);
        var directClient = new InventoryService.InventoryServiceClient(channel);
        await directClient.ReceiveStockAsync(new ReceiveStockRequest
        {
            WarehouseId = warehouseId.ToString(),
            VariantId = variantId.ToString(),
            Quantity = "6",
            IdempotencyKey = Guid.NewGuid().ToString()
        }, headers: InventoryGrpcTests.Authenticated(tenantId));

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Authorization = $"Bearer {tenantId}";
        var accessor = new HttpContextAccessor { HttpContext = httpContext };
        var authenticatedClient = new InventoryService.InventoryServiceClient(
            channel.CreateCallInvoker().Intercept(new InventoryBearerTokenInterceptor(accessor)));
        var balance = await authenticatedClient.GetStockBalanceAsync(new GetStockBalanceRequest
        {
            WarehouseId = warehouseId.ToString(),
            VariantId = variantId.ToString()
        });

        Assert.Equal("6", balance.OnHandQuantity);
    }
}
