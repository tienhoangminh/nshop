extern alias InventoryClient;

using System.Security.Cryptography;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using nShop.Inventory.Api;
using nShop.Inventory.Application.Authorization;
using nShop.Inventory.Domain;
using nShop.Inventory.Infrastructure.Publishing;
using nShop.Security.Abstractions;
using ClientApi = InventoryClient::nShop.Inventory.Api;
using InventoryClient::nShop.Inventory.Client;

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
    private const string ServiceSubject = "real-jwt-service";
    private const string SystemSubject = "real-jwt-system";
    private static readonly ActorIdentity UserActor =
        new(ActorKind.User, TestOidcIssuer.DefaultSubject);
    private static readonly ActorIdentity ServiceActor =
        new(ActorKind.Service, ServiceSubject);
    private static readonly ActorIdentity SystemActor =
        new(ActorKind.System, SystemSubject);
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
        using var factory = CreateFactory(Grants(
            tenantId,
            InventoryPermissions.StockReceive,
            InventoryPermissions.BalanceRead));
        var probe = factory.Probe;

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
        Assert.Equal(1, probe.HandlerInvocationCount);
        Assert.Equal(1, probe.BeginTransactionCount);
        Assert.Equal(1, probe.SaveChangesCount);
        await InventorySideEffectAssertions.AssertSingleReceiveSideEffectsAsync(
            fixture,
            tenantId,
            4);
    }

    [Fact]
    public async Task ValidSignedJwtWithoutRequiredPermissionIsDeniedWithoutSideEffects()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        using var factory = CreateFactory();
        var probe = factory.Probe;
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.ReceiveStockAsync(
                new ReceiveStockRequest
                {
                    WarehouseId = warehouseId.ToString(),
                    VariantId = variantId.ToString(),
                    Quantity = "1",
                    IdempotencyKey = Guid.NewGuid().ToString()
                },
                headers: Bearer(issuer.CreateToken(tenantId))));

        Assert.Equal(StatusCode.PermissionDenied, exception.StatusCode);
        Assert.Equal("Permission denied.", exception.Status.Detail);
        Assert.Equal(0, probe.HandlerInvocationCount);
        Assert.Equal(0, probe.BeginTransactionCount);
        Assert.Equal(0, probe.SaveChangesCount);
        await InventorySideEffectAssertions.AssertNoReceiveSideEffectsAsync(fixture, tenantId);
    }

    [Fact]
    public async Task ValidSignedJwtWithGrantForAnotherTenantIsDeniedWithoutSideEffects()
    {
        var grantedTenantId = Guid.NewGuid();
        var operationTenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        using var factory = CreateFactory(Grants(
            grantedTenantId,
            InventoryPermissions.StockReceive));
        var probe = factory.Probe;
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.ReceiveStockAsync(
                new ReceiveStockRequest
                {
                    WarehouseId = warehouseId.ToString(),
                    VariantId = variantId.ToString(),
                    Quantity = "1",
                    IdempotencyKey = Guid.NewGuid().ToString()
                },
                headers: Bearer(issuer.CreateToken(operationTenantId))));

        Assert.Equal(StatusCode.PermissionDenied, exception.StatusCode);
        Assert.Equal("Permission denied.", exception.Status.Detail);
        Assert.Equal(0, probe.HandlerInvocationCount);
        Assert.Equal(0, probe.BeginTransactionCount);
        Assert.Equal(0, probe.SaveChangesCount);
        await InventorySideEffectAssertions.AssertNoReceiveSideEffectsAsync(
            fixture,
            operationTenantId);
    }

    [Fact]
    public async Task ValidServiceJwtWithExplicitGrantExecutes()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        using var factory = CreateFactory(Grants(
            ServiceActor,
            tenantId,
            InventoryPermissions.StockReceive));
        var probe = factory.Probe;
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var received = await client.ReceiveStockAsync(
            new ReceiveStockRequest
            {
                WarehouseId = warehouseId.ToString(),
                VariantId = variantId.ToString(),
                Quantity = "4",
                IdempotencyKey = Guid.NewGuid().ToString()
            },
            headers: Bearer(issuer.CreateToken(
                tenantId,
                subject: ServiceSubject,
                actorKind: "service")));

        Assert.Equal("4", received.OnHandQuantity);
        Assert.Equal(1, probe.HandlerInvocationCount);
        Assert.Equal(1, probe.BeginTransactionCount);
        Assert.Equal(1, probe.SaveChangesCount);
        await InventorySideEffectAssertions.AssertSingleReceiveSideEffectsAsync(
            fixture,
            tenantId,
            4);
    }

    [Fact]
    public async Task SystemJwtIsDeniedBeforeResolverInvocation()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var resolver = new TestPermissionResolver(Grants(
            SystemActor,
            tenantId,
            InventoryPermissions.StockReceive));
        using var factory = CreateFactory(resolver);
        var probe = factory.Probe;
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.ReceiveStockAsync(
                new ReceiveStockRequest
                {
                    WarehouseId = warehouseId.ToString(),
                    VariantId = variantId.ToString(),
                    Quantity = "1",
                    IdempotencyKey = Guid.NewGuid().ToString()
                },
                headers: Bearer(issuer.CreateToken(
                    tenantId,
                    subject: SystemSubject,
                    actorKind: "system"))));

        Assert.Equal(StatusCode.PermissionDenied, exception.StatusCode);
        Assert.Equal("Permission denied.", exception.Status.Detail);
        Assert.Equal(0, resolver.CallCount);
        Assert.Equal(0, probe.HandlerInvocationCount);
        Assert.Equal(0, probe.BeginTransactionCount);
        Assert.Equal(0, probe.SaveChangesCount);
        await InventorySideEffectAssertions.AssertNoReceiveSideEffectsAsync(fixture, tenantId);
    }

    [Theory]
    [InlineData(null, TestOidcIssuer.DefaultSubject)]
    [InlineData("admin", TestOidcIssuer.DefaultSubject)]
    [InlineData("user", null)]
    [InlineData("user", "")]
    public async Task InvalidActorClaimsFailClosedAsUnauthenticated(
        string? actorKind,
        string? subject)
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var resolver = new TestPermissionResolver(Array.Empty<InventoryGrant>());
        using var factory = CreateFactory(resolver);
        var probe = factory.Probe;
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.ReceiveStockAsync(
                new ReceiveStockRequest
                {
                    WarehouseId = warehouseId.ToString(),
                    VariantId = variantId.ToString(),
                    Quantity = "1",
                    IdempotencyKey = Guid.NewGuid().ToString()
                },
                headers: Bearer(issuer.CreateToken(
                    tenantId,
                    subject: subject,
                    actorKind: actorKind))));

        Assert.Equal(StatusCode.Unauthenticated, exception.StatusCode);
        Assert.Equal("Authentication context is invalid.", exception.Status.Detail);
        Assert.Equal(0, resolver.CallCount);
        Assert.Equal(0, probe.HandlerInvocationCount);
        Assert.Equal(0, probe.BeginTransactionCount);
        Assert.Equal(0, probe.SaveChangesCount);
        await InventorySideEffectAssertions.AssertNoReceiveSideEffectsAsync(fixture, tenantId);
    }

    [Fact]
    public async Task ResolverUnavailableReturnsUnavailableWithoutSideEffects()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var resolver = new TestPermissionResolver(
            Array.Empty<InventoryGrant>(),
            unavailable: true);
        using var factory = CreateFactory(resolver);
        var probe = factory.Probe;
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.ReceiveStockAsync(
                new ReceiveStockRequest
                {
                    WarehouseId = warehouseId.ToString(),
                    VariantId = variantId.ToString(),
                    Quantity = "1",
                    IdempotencyKey = Guid.NewGuid().ToString()
                },
                headers: Bearer(issuer.CreateToken(tenantId))));

        Assert.Equal(StatusCode.Unavailable, exception.StatusCode);
        Assert.Equal("Authorization is unavailable.", exception.Status.Detail);
        Assert.Equal(1, resolver.CallCount);
        Assert.Equal(0, probe.HandlerInvocationCount);
        Assert.Equal(0, probe.BeginTransactionCount);
        Assert.Equal(0, probe.SaveChangesCount);
        await InventorySideEffectAssertions.AssertNoReceiveSideEffectsAsync(fixture, tenantId);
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
        var probe = factory.Probe;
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
        Assert.Equal(0, probe.HandlerInvocationCount);
        Assert.Equal(0, probe.BeginTransactionCount);
        Assert.Equal(0, probe.SaveChangesCount);
        await InventorySideEffectAssertions.AssertNoReceiveSideEffectsAsync(fixture, tenantId);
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
        var probe = factory.Probe;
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
        Assert.Equal("Tenant context is unavailable.", exception.Status.Detail);
        Assert.Equal(0, probe.HandlerInvocationCount);
        Assert.Equal(0, probe.BeginTransactionCount);
        Assert.Equal(0, probe.SaveChangesCount);

        await using var verify = fixture.CreateDbContext(tenantId);
        Assert.Equal(7, (await verify.StockBalances.SingleAsync()).OnHandQuantity);
        Assert.Empty(await verify.StockMovements.ToListAsync());
        Assert.Empty(await verify.InventoryOperationRequests.ToListAsync());
        await InventorySideEffectAssertions.AssertNoStockReceivedOutboxAsync(fixture, tenantId);
    }

    [Fact]
    public async Task TenantACannotReadTenantBData()
    {
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var warehouseB = Guid.NewGuid();
        var variantB = Guid.NewGuid();
        var grants = Grants(tenantB, InventoryPermissions.StockReceive, InventoryPermissions.BalanceRead)
            .Concat(Grants(tenantA, InventoryPermissions.BalanceRead))
            .ToArray();
        using var factory = CreateFactory(grants);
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
        var grants = Grants(
                tenantB,
                InventoryPermissions.StockReceive,
                InventoryPermissions.ReservationReserve)
            .Concat(Grants(tenantA, InventoryPermissions.ReservationFulfill))
            .ToArray();
        using var factory = CreateFactory(grants);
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

    [Fact]
    public async Task RegisteredClientDoesNotForwardAmbientAuthorizationAndUnauthenticatedCallIsRejected()
    {
        var tenantId = Guid.NewGuid();
        using var factory = CreateFactory();

        var ambient = new DefaultHttpContext();
        ambient.Request.Headers.Authorization = "Bearer " + issuer.CreateToken(tenantId);
        using var registered = new RegisteredInventoryClient(
            factory,
            services => services.AddSingleton<IHttpContextAccessor>(
                new HttpContextAccessor { HttpContext = ambient }));

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await registered.Client.GetStockBalanceAsync(new ClientApi.GetStockBalanceRequest
            {
                WarehouseId = Guid.NewGuid().ToString(),
                VariantId = Guid.NewGuid().ToString()
            }));

        Assert.Equal(StatusCode.Unauthenticated, exception.StatusCode);
        Assert.NotEmpty(registered.Recorder.Requests);
        Assert.All(registered.Recorder.Requests, request => Assert.False(request.HasAuthorization));
    }

    [Fact]
    public async Task RegisteredClientAuthenticatesWithExplicitSignedJwt()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        using var factory = CreateFactory(Grants(
            tenantId,
            InventoryPermissions.StockReceive,
            InventoryPermissions.BalanceRead));
        using var registered = new RegisteredInventoryClient(factory);

        var headers = Bearer(issuer.CreateToken(tenantId));
        await registered.Client.ReceiveStockAsync(
            new ClientApi.ReceiveStockRequest
            {
                WarehouseId = warehouseId.ToString(),
                VariantId = variantId.ToString(),
                Quantity = "4",
                IdempotencyKey = Guid.NewGuid().ToString()
            },
            headers: headers);

        var balance = await registered.Client.GetStockBalanceAsync(
            new ClientApi.GetStockBalanceRequest
            {
                WarehouseId = warehouseId.ToString(),
                VariantId = variantId.ToString()
            },
            headers: headers);

        Assert.Equal("4", balance.OnHandQuantity);
        Assert.All(registered.Recorder.Requests, request => Assert.True(request.HasAuthorization));
    }

    [Theory]
    [InlineData("wrong-issuer")]
    [InlineData("wrong-audience")]
    [InlineData("invalid-signature")]
    [InlineData("expired")]
    public async Task RegisteredClientRejectsInvalidSignedJwt(string kind)
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        using var factory = CreateFactory();
        using var registered = new RegisteredInventoryClient(factory);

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
            await registered.Client.ReceiveStockAsync(
                new ClientApi.ReceiveStockRequest
                {
                    WarehouseId = warehouseId.ToString(),
                    VariantId = variantId.ToString(),
                    Quantity = "1",
                    IdempotencyKey = Guid.NewGuid().ToString()
                },
                headers: Bearer(token)));

        Assert.Equal(StatusCode.Unauthenticated, exception.StatusCode);
        Assert.All(registered.Recorder.Requests, request => Assert.True(request.HasAuthorization));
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

    private static InventoryGrant[] Grants(Guid tenantId, params string[] permissions) =>
        Grants(UserActor, tenantId, permissions);

    private static InventoryGrant[] Grants(
        ActorIdentity actor,
        Guid tenantId,
        params string[] permissions) =>
        permissions
            .Select(permission => new InventoryGrant(actor, tenantId, permission))
            .ToArray();

    private RealJwtInventoryApiFactory CreateFactory(params InventoryGrant[] grants) =>
        CreateFactory(new TestPermissionResolver(grants));

    private RealJwtInventoryApiFactory CreateFactory(TestPermissionResolver resolver)
    {
        using (var context = fixture.CreateDbContext(Guid.NewGuid()))
        {
            context.Database.Migrate();
        }

        return new RealJwtInventoryApiFactory(
            fixture.ConnectionString,
            issuer,
            resolver);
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
        TestOidcIssuer issuer,
        IPermissionResolver permissionResolver)
        : WebApplicationFactory<Program>
    {
        private readonly AuthorizationPipelineProbe probe = new();

        public AuthorizationPipelineProbe Probe => probe;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("IntegrationTest");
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

                services.AddAuthorizationPipelineProbe(probe);

                services.RemoveAll<IPermissionResolver>();
                services.AddSingleton(permissionResolver);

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

    /// <summary>
    /// Resolves the typed Inventory client from <see cref="InventoryClientRegistrationExtensions.RegisterInventoryClient"/>
    /// while routing its HTTP traffic to the in-memory test server.
    /// </summary>
    private sealed class RegisteredInventoryClient : IDisposable
    {
        private readonly ServiceProvider provider;

        public RegisteredInventoryClient(
            RealJwtInventoryApiFactory factory,
            Action<IServiceCollection>? configureServices = null)
        {
            Recorder = new RecordingHandler(factory.Server.CreateHandler());
            var services = new ServiceCollection();
            services.RegisterInventoryClient(factory.Server.BaseAddress.ToString());
            services.AddPassThroughServiceEndpointProvider();
            services.ConfigureHttpClientDefaults(http =>
                http.ConfigurePrimaryHttpMessageHandler(() => Recorder));
            configureServices?.Invoke(services);

            provider = services.BuildServiceProvider();
            Client = provider.GetRequiredService<ClientApi.InventoryService.InventoryServiceClient>();
        }

        public ClientApi.InventoryService.InventoryServiceClient Client { get; }

        public RecordingHandler Recorder { get; }

        public void Dispose() => provider.Dispose();
    }

    private sealed class RecordingHandler(HttpMessageHandler innerHandler)
        : DelegatingHandler(innerHandler)
    {
        public List<RecordedRequest> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var hasAuthorization = request.Headers.TryGetValues("authorization", out var values);
            Requests.Add(new RecordedRequest(
                hasAuthorization,
                values is null ? null : string.Join(",", values)));
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed record RecordedRequest(bool HasAuthorization, string? Authorization);
}
