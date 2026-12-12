using System.Security.Claims;
using System.Text.Encodings.Web;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using nShop.Inventory.Api;
using nShop.Inventory.Infrastructure.Persistence;
using nShop.Inventory.Infrastructure.Publishing;

namespace nShop.Inventory.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class InventoryGrpcTests(PostgreSqlFixture fixture)
{
    [Fact]
    public async Task ReceiveReserveReleaseAndReadBalanceUsePostgresAndTenantClaim()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        await client.ReceiveStockAsync(new ReceiveStockRequest
        {
            WarehouseId = warehouseId.ToString(),
            VariantId = variantId.ToString(),
            Quantity = "8.000",
            IdempotencyKey = Guid.NewGuid().ToString()
        }, headers: Authenticated(tenantId));

        var reservation = await client.ReserveStockAsync(new ReserveStockRequest
        {
            ReservationRequestId = Guid.NewGuid().ToString(),
            WarehouseId = warehouseId.ToString(),
            VariantId = variantId.ToString(),
            Quantity = "3.000"
        }, headers: Authenticated(tenantId));
        Assert.Equal(StockReservationStatus.Reserved, reservation.Status);

        var released = await client.ReleaseStockReservationAsync(new ReleaseStockReservationRequest
        {
            ReservationId = reservation.ReservationId
        }, headers: Authenticated(tenantId));
        Assert.Equal(StockReservationStatus.Released, released.Status);

        var balance = await client.GetStockBalanceAsync(new GetStockBalanceRequest
        {
            WarehouseId = warehouseId.ToString(),
            VariantId = variantId.ToString()
        }, headers: Authenticated(tenantId));
        Assert.Equal("8", balance.OnHandQuantity);
        Assert.Equal("0", balance.ReservedQuantity);
        Assert.Equal("8", balance.AvailableQuantity);
    }

    [Fact]
    public async Task ReservationCanBeFulfilledAndRepeatedRequestIsIdempotent()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var reservationRequestId = Guid.NewGuid();
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);
        var headers = Authenticated(tenantId);

        await ReceiveAsync(client, tenantId, warehouseId, variantId, "5.000");
        var request = new ReserveStockRequest
        {
            ReservationRequestId = reservationRequestId.ToString(),
            WarehouseId = warehouseId.ToString(),
            VariantId = variantId.ToString(),
            Quantity = "2.000"
        };
        var first = await client.ReserveStockAsync(request, headers: headers);
        var retry = await client.ReserveStockAsync(request, headers: headers);
        Assert.Equal(first.ReservationId, retry.ReservationId);

        var details = await client.GetStockReservationAsync(new GetStockReservationRequest
        {
            ReservationId = first.ReservationId
        }, headers: headers);
        Assert.Equal(StockReservationStatus.Reserved, details.Status);

        var fulfilled = await client.FulfillStockReservationAsync(new FulfillStockReservationRequest
        {
            ReservationId = first.ReservationId
        }, headers: headers);
        Assert.Equal(StockReservationStatus.Fulfilled, fulfilled.Status);
        Assert.NotNull(fulfilled.FulfilledAt);

        var balance = await client.GetStockBalanceAsync(new GetStockBalanceRequest
        {
            WarehouseId = warehouseId.ToString(),
            VariantId = variantId.ToString()
        }, headers: headers);
        Assert.Equal("3", balance.OnHandQuantity);
    }

    [Fact]
    public async Task InsufficientStockIsFailedPrecondition()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        await ReceiveAsync(client, tenantId, warehouseId, variantId, "2");
        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.ReserveStockAsync(new ReserveStockRequest
            {
                ReservationRequestId = Guid.NewGuid().ToString(),
                WarehouseId = warehouseId.ToString(),
                VariantId = variantId.ToString(),
                Quantity = "3"
            }, headers: Authenticated(tenantId)));

        Assert.Equal(StatusCode.FailedPrecondition, exception.StatusCode);
    }

    [Fact]
    public async Task StockOperationsPreserveDecimalPrecisionAndSupportTransfers()
    {
        var tenantId = Guid.NewGuid();
        var sourceWarehouseId = Guid.NewGuid();
        var destinationWarehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var headers = Authenticated(tenantId);
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var received = await client.ReceiveStockAsync(new ReceiveStockRequest
        {
            WarehouseId = sourceWarehouseId.ToString(),
            VariantId = variantId.ToString(),
            Quantity = "1.234",
            IdempotencyKey = Guid.NewGuid().ToString()
        }, headers: headers);
        Assert.Equal("1.234", received.OnHandQuantity);

        var returned = await client.ReturnStockAsync(new ReturnStockRequest
        {
            WarehouseId = sourceWarehouseId.ToString(),
            VariantId = variantId.ToString(),
            Quantity = "0.001",
            IdempotencyKey = Guid.NewGuid().ToString()
        }, headers: headers);
        Assert.Equal("1.235", returned.OnHandQuantity);

        var adjusted = await client.AdjustStockAsync(new AdjustStockRequest
        {
            WarehouseId = sourceWarehouseId.ToString(),
            VariantId = variantId.ToString(),
            QuantityChange = "0.002",
            IdempotencyKey = Guid.NewGuid().ToString()
        }, headers: headers);
        Assert.Equal("1.237", adjusted.OnHandQuantity);

        var transferId = Guid.NewGuid();
        var transfer = await client.TransferStockAsync(new TransferStockRequest
        {
            SourceWarehouseId = sourceWarehouseId.ToString(),
            DestinationWarehouseId = destinationWarehouseId.ToString(),
            VariantId = variantId.ToString(),
            Quantity = "0.237",
            TransferId = transferId.ToString(),
            IdempotencyKey = Guid.NewGuid().ToString()
        }, headers: headers);
        Assert.Equal(transferId.ToString(), transfer.TransferId);

        var source = await client.GetStockBalanceAsync(new GetStockBalanceRequest
        {
            WarehouseId = sourceWarehouseId.ToString(),
            VariantId = variantId.ToString()
        }, headers: headers);
        var destination = await client.GetStockBalanceAsync(new GetStockBalanceRequest
        {
            WarehouseId = destinationWarehouseId.ToString(),
            VariantId = variantId.ToString()
        }, headers: headers);
        Assert.Equal("1", source.OnHandQuantity);
        Assert.Equal("0.237", destination.OnHandQuantity);
    }

    [Fact]
    public async Task IdempotentStockOperationReplaysAndRejectsChangedPayload()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var key = Guid.NewGuid();
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);
        var request = new ReceiveStockRequest
        {
            WarehouseId = warehouseId.ToString(),
            VariantId = variantId.ToString(),
            Quantity = "5.125",
            IdempotencyKey = key.ToString()
        };

        var first = await client.ReceiveStockAsync(request, headers: Authenticated(tenantId));
        var replay = await client.ReceiveStockAsync(request, headers: Authenticated(tenantId));
        Assert.Equal(first.OnHandQuantity, replay.OnHandQuantity);
        var changedRequest = request.Clone();
        changedRequest.Quantity = "7.125";
        var conflict = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.ReceiveStockAsync(changedRequest, headers: Authenticated(tenantId)));
        Assert.Equal(StatusCode.AlreadyExists, conflict.StatusCode);

        await using var verify = fixture.CreateDbContext(tenantId);
        Assert.Equal(5.125m, (await verify.StockBalances.SingleAsync()).OnHandQuantity);
        Assert.Single(await verify.StockMovements.ToListAsync());
    }

    [Fact]
    public async Task TenantIsolationAndAuthenticationAreEnforcedByGrpc()
    {
        var tenantId = Guid.NewGuid();
        var otherTenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);
        await ReceiveAsync(client, tenantId, warehouseId, variantId, "4");
        var request = new GetStockBalanceRequest
        {
            WarehouseId = warehouseId.ToString(),
            VariantId = variantId.ToString()
        };

        var unauthenticated = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetStockBalanceAsync(request));
        Assert.Equal(StatusCode.Unauthenticated, unauthenticated.StatusCode);

        var isolated = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetStockBalanceAsync(request, headers: Authenticated(otherTenantId)));
        Assert.Equal(StatusCode.NotFound, isolated.StatusCode);

        var invalidTenant = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetStockBalanceAsync(request, headers: Authenticated(Guid.Empty)));
        Assert.Equal(StatusCode.PermissionDenied, invalidTenant.StatusCode);
    }

    [Fact]
    public async Task InvalidIdentifiersAndInexactQuantityReturnInvalidArgument()
    {
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var invalidId = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetStockBalanceAsync(new GetStockBalanceRequest
            {
                WarehouseId = "not-a-guid",
                VariantId = Guid.NewGuid().ToString()
            }, headers: Authenticated(Guid.NewGuid())));
        Assert.Equal(StatusCode.InvalidArgument, invalidId.StatusCode);

        var invalidQuantity = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.ReceiveStockAsync(new ReceiveStockRequest
            {
                WarehouseId = Guid.NewGuid().ToString(),
                VariantId = Guid.NewGuid().ToString(),
                Quantity = "1.0001",
                IdempotencyKey = Guid.NewGuid().ToString()
            }, headers: Authenticated(Guid.NewGuid())));
        Assert.Equal(StatusCode.InvalidArgument, invalidQuantity.StatusCode);
    }

    [Fact]
    public async Task CancellationTokenCancelsGrpcCall()
    {
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetStockBalanceAsync(new GetStockBalanceRequest
            {
                WarehouseId = Guid.NewGuid().ToString(),
                VariantId = Guid.NewGuid().ToString()
            }, headers: Authenticated(Guid.NewGuid()), cancellationToken: cancellation.Token));
        Assert.Equal(StatusCode.Cancelled, exception.StatusCode);
    }

    [Fact]
    public void ProductionStartupRequiresJwtAuthority()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            production: true,
            audience: "inventory-api");

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(
            "Authentication:Authority must be configured outside Development.",
            exception.ToString());
    }

    [Fact]
    public void ProductionStartupRequiresJwtAudience()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            production: true,
            authority: "https://identity.example.test");

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(
            "Authentication:Audience must be configured outside Development.",
            exception.ToString());
    }

    [Fact]
    public void ProductionStartupRejectsInvalidJwtAuthorityUrl()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            production: true,
            authority: "not-a-url",
            audience: "inventory-api");

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(
            "Authentication:Authority must be an absolute HTTPS URL.",
            exception.ToString());
    }

    [Fact]
    public void ProductionStartupRejectsAnInsecureJwtAuthority()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            production: true,
            authority: "http://identity.example.test",
            audience: "inventory-api");

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(
            "Authentication:Authority must be an absolute HTTPS URL",
            exception.ToString());
    }

    [Fact]
    public void DevelopmentStartupAllowsMissingJwtConfiguration()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            production: false);

        using var client = factory.CreateClient();

        Assert.NotNull(client);
    }

    [Fact]
    public void ValidJwtConfigurationExplicitlySetsTokenValidationOptions()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            production: true,
            authority: "https://identity.example.test",
            audience: "inventory-api");
        using var _ = factory.CreateClient();

        var optionsMonitor =
            factory.Services.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>();
        var options = optionsMonitor.Get(JwtBearerDefaults.AuthenticationScheme);
        var parameters = options.TokenValidationParameters;

        Assert.Equal("https://identity.example.test", options.Authority);
        Assert.Equal("inventory-api", options.Audience);
        Assert.True(parameters.ValidateIssuer);
        Assert.True(parameters.ValidateAudience);
        Assert.True(parameters.ValidateIssuerSigningKey);
        Assert.True(parameters.ValidateLifetime);
        Assert.True(parameters.RequireSignedTokens);
        Assert.True(parameters.RequireExpirationTime);
        Assert.Equal("inventory-api", parameters.ValidAudience);
        Assert.Equal(TimeSpan.FromMinutes(5), parameters.ClockSkew);
    }

    private async Task ReceiveAsync(
        InventoryService.InventoryServiceClient client,
        Guid tenantId,
        Guid warehouseId,
        Guid variantId,
        string quantity)
    {
        await client.ReceiveStockAsync(new ReceiveStockRequest
        {
            WarehouseId = warehouseId.ToString(),
            VariantId = variantId.ToString(),
            Quantity = quantity,
            IdempotencyKey = Guid.NewGuid().ToString()
        }, headers: Authenticated(tenantId));
    }

    internal InventoryApiFactory CreateFactory()
    {
        using (var context = fixture.CreateDbContext(Guid.NewGuid()))
        {
            context.Database.Migrate();
        }

        return new InventoryApiFactory(fixture.ConnectionString);
    }

    internal static GrpcChannel CreateChannel(InventoryApiFactory factory) =>
        GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = factory.Server.CreateHandler()
        });

    internal static Metadata Authenticated(Guid tenantId) =>
    [
        new Metadata.Entry("x-test-authenticated", "true"),
        new Metadata.Entry("x-test-tenant", tenantId.ToString())
    ];

    internal sealed class InventoryApiFactory(
        string connectionString,
        bool production = false,
        string? authority = null,
        string? audience = null) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            if (production)
            {
                builder.UseEnvironment("Production");
            }

            builder.UseSetting("ConnectionStrings:inventory-db", connectionString);
            builder.UseSetting("ConnectionStrings:event-bus", "localhost:9092");
            if (authority is not null)
            {
                builder.UseSetting("Authentication:Authority", authority);
            }

            if (audience is not null)
            {
                builder.UseSetting("Authentication:Audience", audience);
            }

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

                services.AddAuthentication("InventoryTest")
                    .AddScheme<AuthenticationSchemeOptions, InventoryTestAuthenticationHandler>(
                        "InventoryTest",
                        _ => { });
            });
        }
    }

    private sealed class InventoryTestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var isTestAuthenticated = Request.Headers.ContainsKey("X-Test-Authenticated");
            var bearerToken = Request.Headers.Authorization.ToString();
            if (!isTestAuthenticated &&
                (!bearerToken.StartsWith("Bearer ", StringComparison.Ordinal) ||
                 !Guid.TryParse(bearerToken["Bearer ".Length..], out _)))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, "integration-test-user")
            };
            if (Request.Headers.TryGetValue("X-Test-Tenant", out var tenantClaim))
            {
                claims.Add(new Claim("tenant_id", tenantClaim.ToString()));
            }
            else if (!isTestAuthenticated && Guid.TryParse(bearerToken["Bearer ".Length..], out var bearerTenantId))
            {
                claims.Add(new Claim("tenant_id", bearerTenantId.ToString()));
            }

            var identity = new ClaimsIdentity(claims, Scheme.Name);
            var principal = new ClaimsPrincipal(identity);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(principal, Scheme.Name)));
        }
    }
}
