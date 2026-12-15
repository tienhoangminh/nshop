using System.Security.Cryptography;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using nShop.Inventory.Api;
using nShop.Inventory.Domain;
using nShop.Inventory.Infrastructure.Publishing;

namespace nShop.Inventory.IntegrationTests;

/// <summary>
/// Exercises the real ASP.NET Core JwtBearer authentication pipeline with cryptographically
/// signed JWTs issued by a local OIDC test issuer. These tests deliberately do not use the
/// InventoryTestAuthenticationHandler: the host uses the actual JwtBearer default scheme.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class RealJwtInventoryGrpcTests(PostgreSqlFixture fixture)
    : IAsyncLifetime
{
    private TestOidcIssuer issuer = null!;

    public async Task InitializeAsync()
    {
        issuer = new TestOidcIssuer();
        await issuer.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await issuer.DisposeAsync();
    }

    [Fact]
    public async Task ValidSignedJwtAuthenticatesAndBusinessFlowExecutes()
    {
        var tenantId = Guid.NewGuid();
        using var factory = CreateFactory();

        var jwtOptions = factory.Services
            .GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(JwtBearerDefaults.AuthenticationScheme);
        var metadata = await jwtOptions.ConfigurationManager!.GetConfigurationAsync(
            CancellationToken.None);

        Assert.Equal(issuer.Authority, metadata.Issuer);
        Assert.NotEmpty(metadata.SigningKeys);

        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();

        await client.ReceiveStockAsync(
            new ReceiveStockRequest
            {
                WarehouseId = warehouseId.ToString(),
                VariantId = variantId.ToString(),
                Quantity = "4",
                IdempotencyKey = Guid.NewGuid().ToString()
            },
            headers: Bearer(issuer.CreateToken(tenantId)));

        var balance = await client.GetStockBalanceAsync(
            new GetStockBalanceRequest
            {
                WarehouseId = warehouseId.ToString(),
                VariantId = variantId.ToString()
            },
            headers: Bearer(issuer.CreateToken(tenantId)));

        Assert.Equal("4", balance.OnHandQuantity);
    }

    [Theory]
    [InlineData("wrong-issuer")]
    [InlineData("wrong-audience")]
    [InlineData("invalid-signature")]
    [InlineData("expired")]
    public async Task InvalidJwtIsRejectedAndBusinessOperationIsNotExecuted(string kind)
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var token = kind switch
        {
            "wrong-issuer" => issuer.CreateToken(
                tenantId,
                issuer: issuer.Authority + "/wrong"),
            "wrong-audience" => issuer.CreateToken(
                tenantId,
                audience: "another-api"),
            "invalid-signature" => CreateTokenWithDifferentSigningKey(tenantId),
            "expired" => CreateExpiredToken(tenantId),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.ReceiveStockAsync(
                new ReceiveStockRequest
                {
                    WarehouseId = warehouseId.ToString(),
                    VariantId = variantId.ToString(),
                    Quantity = "1",
                    IdempotencyKey = Guid.NewGuid().ToString()
                },
                headers: Bearer(token)));

        Assert.Equal(StatusCode.Unauthenticated, exception.StatusCode);

        await using var verify = fixture.CreateDbContext(tenantId);
        Assert.Empty(await verify.StockBalances.ToListAsync());
        Assert.Empty(await verify.StockMovements.ToListAsync());
        Assert.Empty(await verify.InventoryOperationRequests.ToListAsync());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task AuthenticatedJwtWithoutValidTenantIsRejectedWithoutDataChange(string? tenantClaim)
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        await SeedBalance(tenantId, warehouseId, variantId, 7);
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.ReceiveStockAsync(
                new ReceiveStockRequest
                {
                    WarehouseId = warehouseId.ToString(),
                    VariantId = variantId.ToString(),
                    Quantity = "3",
                    IdempotencyKey = Guid.NewGuid().ToString()
                },
                headers: Bearer(issuer.CreateToken(tenantId: null, tenantClaim: tenantClaim))));

        Assert.Equal(StatusCode.PermissionDenied, exception.StatusCode);

        await using var verify = fixture.CreateDbContext(tenantId);
        Assert.Equal(7, (await verify.StockBalances.SingleAsync()).OnHandQuantity);
        Assert.Empty(await verify.StockMovements.ToListAsync());
        Assert.Empty(await verify.InventoryOperationRequests.ToListAsync());
    }

    [Fact]
    public async Task TenantACannotReadTenantBData()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var warehouseB = Guid.NewGuid();
        var variantB = Guid.NewGuid();
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        await client.ReceiveStockAsync(
            new ReceiveStockRequest
            {
                WarehouseId = warehouseB.ToString(),
                VariantId = variantB.ToString(),
                Quantity = "9",
                IdempotencyKey = Guid.NewGuid().ToString()
            },
            headers: Bearer(issuer.CreateToken(tenantB)));

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetStockBalanceAsync(
                new GetStockBalanceRequest
                {
                    WarehouseId = warehouseB.ToString(),
                    VariantId = variantB.ToString()
                },
                headers: Bearer(issuer.CreateToken(tenantA))));

        Assert.Equal(StatusCode.NotFound, exception.StatusCode);

        var tenantBBalance = await client.GetStockBalanceAsync(
            new GetStockBalanceRequest
            {
                WarehouseId = warehouseB.ToString(),
                VariantId = variantB.ToString()
            },
            headers: Bearer(issuer.CreateToken(tenantB)));
        Assert.Equal("9", tenantBBalance.OnHandQuantity);
    }

    [Fact]
    public async Task TenantACannotModifyTenantBDataAndPersistedStateIsPreserved()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var warehouseB = Guid.NewGuid();
        var variantB = Guid.NewGuid();
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        await client.ReceiveStockAsync(
            new ReceiveStockRequest
            {
                WarehouseId = warehouseB.ToString(),
                VariantId = variantB.ToString(),
                Quantity = "9",
                IdempotencyKey = Guid.NewGuid().ToString()
            },
            headers: Bearer(issuer.CreateToken(tenantB)));

        var reservation = await client.ReserveStockAsync(
            new ReserveStockRequest
            {
                ReservationRequestId = Guid.NewGuid().ToString(),
                WarehouseId = warehouseB.ToString(),
                VariantId = variantB.ToString(),
                Quantity = "4"
            },
            headers: Bearer(issuer.CreateToken(tenantB)));
        Assert.Equal(StockReservationStatus.Reserved, reservation.Status);

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.FulfillStockReservationAsync(
                new FulfillStockReservationRequest
                {
                    ReservationId = reservation.ReservationId
                },
                headers: Bearer(issuer.CreateToken(tenantA))));

        Assert.Equal(StatusCode.NotFound, exception.StatusCode);

        await using var verifyTenantB = fixture.CreateDbContext(tenantB);
        var balanceB = await verifyTenantB.StockBalances.SingleAsync();
        Assert.Equal(9, balanceB.OnHandQuantity);
        Assert.Equal(4, balanceB.ReservedQuantity);
        var reservationB = await verifyTenantB.StockReservations.SingleAsync();
        Assert.Equal(
            nShop.Inventory.Domain.StockReservationStatus.Reserved,
            reservationB.Status);
        var movementsB = await verifyTenantB.StockMovements.ToListAsync();
        Assert.Single(movementsB);
        Assert.Equal(StockMovementType.Receipt, movementsB[0].Type);

        await using var verifyTenantA = fixture.CreateDbContext(tenantA);
        Assert.Empty(await verifyTenantA.StockBalances.ToListAsync());
        Assert.Empty(await verifyTenantA.StockReservations.ToListAsync());
        Assert.Empty(await verifyTenantA.StockMovements.ToListAsync());
    }

    private string CreateTokenWithDifferentSigningKey(Guid tenantId)
    {
        using var differentKey = RSA.Create(2048);
        return issuer.CreateToken(tenantId, signingKey: differentKey);
    }

    private string CreateExpiredToken(Guid tenantId)
    {
        var expiredAt = DateTime.UtcNow.AddMinutes(-30);
        return issuer.CreateToken(
            tenantId,
            expires: expiredAt,
            notBefore: expiredAt.AddMinutes(-5));
    }

    private async Task SeedBalance(
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        decimal quantity)
    {
        await using var dbContext = fixture.CreateDbContext(tenantId);
        await dbContext.Database.MigrateAsync();
        await dbContext.StockBalances.AddAsync(
            StockBalance.Create(tenantId, warehouseId, variantId, quantity));
        await dbContext.SaveChangesAsync();
    }

    private RealJwtInventoryApiFactory CreateFactory()
    {
        using (var context = fixture.CreateDbContext(Guid.NewGuid()))
        {
            context.Database.Migrate();
        }

        return new RealJwtInventoryApiFactory(fixture.ConnectionString, issuer);
    }

    private static GrpcChannel CreateChannel(RealJwtInventoryApiFactory factory) =>
        GrpcChannel.ForAddress(
            "http://localhost",
            new GrpcChannelOptions
            {
                HttpHandler = factory.Server.CreateHandler()
            });

    private static Metadata Bearer(string token) =>
        new()
        {
            new Metadata.Entry("authorization", "Bearer " + token)
        };

    /// <summary>
    /// A test factory that keeps the default JwtBearer scheme (no InventoryTestAuthenticationHandler),
    /// pointing the API at the local test issuer while preserving RequireHttpsMetadata.
    /// </summary>
    private sealed class RealJwtInventoryApiFactory(
        string connectionString,
        TestOidcIssuer issuer)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("ConnectionStrings:inventory-db", connectionString);
            builder.UseSetting("ConnectionStrings:event-bus", "localhost:9092");
            builder.UseSetting("Authentication:Authority", issuer.Authority);
            builder.UseSetting("Authentication:Audience", TestOidcIssuer.Audience);

            builder.ConfigureTestServices(services =>
            {
                foreach (var descriptor in services
                             .Where(descriptor =>
                                 descriptor.ServiceType == typeof(IHostedService) &&
                                 descriptor.ImplementationType == typeof(OutboxPublisherBackgroundService))
                             .ToArray())
                {
                    services.Remove(descriptor);
                }

                // Configure (not PostConfigure) so the backchannel handler is assigned before
                // JwtBearerPostConfigureOptions creates the metadata ConfigurationManager.
                services.Configure<JwtBearerOptions>(
                    JwtBearerDefaults.AuthenticationScheme,
                    options =>
                    {
                        options.RequireHttpsMetadata = true;
                        options.BackchannelHttpHandler = issuer.CreateBackchannelHandler();
                    });
            });
        }
    }
}
