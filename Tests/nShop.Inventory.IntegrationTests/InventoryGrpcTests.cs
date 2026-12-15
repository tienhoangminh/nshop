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
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using nShop.Inventory.Api;
using nShop.Inventory.Application.Authorization;
using nShop.Inventory.Infrastructure.Persistence;
using nShop.Inventory.Infrastructure.Publishing;
using nShop.Security.Abstractions;

namespace nShop.Inventory.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class InventoryGrpcTests(PostgreSqlFixture fixture)
{
    private static readonly ActorIdentity TestUser =
        new(ActorKind.User, "integration-test-user");
    [Fact]
    public async Task ReceiveReserveReleaseAndReadBalanceUsePostgresAndTenantClaim()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        using var factory = CreateFactory(Grants(
            tenantId,
            InventoryPermissions.StockReceive,
            InventoryPermissions.ReservationReserve,
            InventoryPermissions.ReservationRelease,
            InventoryPermissions.BalanceRead));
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
        using var factory = CreateFactory(Grants(
            tenantId,
            InventoryPermissions.StockReceive,
            InventoryPermissions.ReservationReserve,
            InventoryPermissions.ReservationRead,
            InventoryPermissions.ReservationFulfill,
            InventoryPermissions.BalanceRead));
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
        using var factory = CreateFactory(Grants(
            tenantId,
            InventoryPermissions.StockReceive,
            InventoryPermissions.ReservationReserve));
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
        using var factory = CreateFactory(Grants(
            tenantId,
            InventoryPermissions.StockReceive,
            InventoryPermissions.StockReturn,
            InventoryPermissions.StockAdjust,
            InventoryPermissions.StockTransfer,
            InventoryPermissions.BalanceRead));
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
        using var factory = CreateFactory(Grants(
            tenantId,
            InventoryPermissions.StockReceive));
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
        var grants = Grants(tenantId, InventoryPermissions.StockReceive)
            .Concat(Grants(otherTenantId, InventoryPermissions.BalanceRead))
            .ToArray();
        using var factory = CreateFactory(grants);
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
        var tenantId = Guid.NewGuid();
        using var factory = CreateFactory(Grants(tenantId, InventoryPermissions.BalanceRead));
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetStockBalanceAsync(new GetStockBalanceRequest
            {
                WarehouseId = Guid.NewGuid().ToString(),
                VariantId = Guid.NewGuid().ToString()
            }, headers: Authenticated(tenantId), cancellationToken: cancellation.Token));
        Assert.Equal(StatusCode.Cancelled, exception.StatusCode);
    }

    [Fact]
    public async Task MissingActorKindIsUnauthenticated()
    {
        var tenantId = Guid.NewGuid();
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetStockBalanceAsync(new GetStockBalanceRequest
            {
                WarehouseId = Guid.NewGuid().ToString(),
                VariantId = Guid.NewGuid().ToString()
            }, headers: Authenticated(tenantId, actorKind: null)));

        Assert.Equal(StatusCode.Unauthenticated, exception.StatusCode);
        Assert.Equal("Authentication context is invalid.", exception.Status.Detail);
    }

    [Fact]
    public async Task UnknownActorKindIsUnauthenticated()
    {
        var tenantId = Guid.NewGuid();
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetStockBalanceAsync(new GetStockBalanceRequest
            {
                WarehouseId = Guid.NewGuid().ToString(),
                VariantId = Guid.NewGuid().ToString()
            }, headers: Authenticated(tenantId, actorKind: "admin")));

        Assert.Equal(StatusCode.Unauthenticated, exception.StatusCode);
    }

    [Fact]
    public async Task DuplicateActorKindIsUnauthenticated()
    {
        var tenantId = Guid.NewGuid();
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetStockBalanceAsync(new GetStockBalanceRequest
            {
                WarehouseId = Guid.NewGuid().ToString(),
                VariantId = Guid.NewGuid().ToString()
            }, headers: Authenticated(tenantId, duplicateActorKind: true)));

        Assert.Equal(StatusCode.Unauthenticated, exception.StatusCode);
    }

    [Fact]
    public async Task MissingSubjectIsUnauthenticated()
    {
        var tenantId = Guid.NewGuid();
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetStockBalanceAsync(new GetStockBalanceRequest
            {
                WarehouseId = Guid.NewGuid().ToString(),
                VariantId = Guid.NewGuid().ToString()
            }, headers: Authenticated(tenantId, subject: null)));

        Assert.Equal(StatusCode.Unauthenticated, exception.StatusCode);
    }

    [Fact]
    public async Task DuplicateSubjectIsUnauthenticated()
    {
        var tenantId = Guid.NewGuid();
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetStockBalanceAsync(new GetStockBalanceRequest
            {
                WarehouseId = Guid.NewGuid().ToString(),
                VariantId = Guid.NewGuid().ToString()
            }, headers: Authenticated(tenantId, duplicateSubject: true)));

        Assert.Equal(StatusCode.Unauthenticated, exception.StatusCode);
    }

    [Fact]
    public async Task MissingTenantIsPermissionDenied()
    {
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetStockBalanceAsync(new GetStockBalanceRequest
            {
                WarehouseId = Guid.NewGuid().ToString(),
                VariantId = Guid.NewGuid().ToString()
            }, headers: Authenticated(null)));

        Assert.Equal(StatusCode.PermissionDenied, exception.StatusCode);
        Assert.Equal("Tenant context is unavailable.", exception.Status.Detail);
    }

    [Fact]
    public async Task EmptyTenantIsPermissionDenied()
    {
        using var factory = CreateFactory();
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.GetStockBalanceAsync(new GetStockBalanceRequest
            {
                WarehouseId = Guid.NewGuid().ToString(),
                VariantId = Guid.NewGuid().ToString()
            }, headers: Authenticated(Guid.Empty)));

        Assert.Equal(StatusCode.PermissionDenied, exception.StatusCode);
        Assert.Equal("Tenant context is unavailable.", exception.Status.Detail);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("empty")]
    [InlineData("whitespace")]
    [InlineData("zero")]
    [InlineData("malformed")]
    [InlineData("duplicate-identical")]
    [InlineData("duplicate-conflicting")]
    [InlineData("whitespace-padded")]
    public async Task InvalidTenantClaimsAreRejectedBeforePermissionResolutionAndSideEffects(
        string mode)
    {
        var tenantId = Guid.NewGuid();
        var resolver = new CountingDevelopmentPermissionResolver(Grants(
            tenantId,
            InventoryPermissions.StockReceive));
        using (var context = fixture.CreateDbContext(Guid.NewGuid()))
        {
            context.Database.Migrate();
        }

        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            permissionResolver: resolver);
        var probe = factory.Probe;
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var headers = mode switch
        {
            "missing" => Authenticated(null),
            "empty" => Authenticated(tenantId, tenantMode: "empty"),
            "whitespace" => Authenticated(tenantId, tenantMode: "whitespace"),
            "zero" => Authenticated(Guid.Empty),
            "malformed" => Authenticated(tenantId, tenantMode: "malformed"),
            "duplicate-identical" => Authenticated(tenantId, tenantMode: "duplicate-identical"),
            "duplicate-conflicting" => Authenticated(tenantId, tenantMode: "duplicate-conflicting"),
            "whitespace-padded" => Authenticated(tenantId, tenantMode: "whitespace-padded"),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.ReceiveStockAsync(new ReceiveStockRequest
            {
                WarehouseId = Guid.NewGuid().ToString(),
                VariantId = Guid.NewGuid().ToString(),
                Quantity = "1",
                IdempotencyKey = Guid.NewGuid().ToString()
            }, headers: headers));

        Assert.Equal(StatusCode.PermissionDenied, exception.StatusCode);
        Assert.Equal("Tenant context is unavailable.", exception.Status.Detail);
        Assert.Equal(0, resolver.CallCount);
        Assert.Equal(0, probe.HandlerInvocationCount);
        Assert.Equal(0, probe.BeginTransactionCount);
        Assert.Equal(0, probe.SaveChangesCount);
        await InventorySideEffectAssertions.AssertNoReceiveSideEffectsAsync(fixture, tenantId);
    }

    [Fact]
    public async Task MissingPermissionIsDeniedBeforeSideEffects()
    {
        var tenantId = Guid.NewGuid();
        using var factory = CreateFactory();
        var probe = factory.Probe;
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.ReceiveStockAsync(new ReceiveStockRequest
            {
                WarehouseId = Guid.NewGuid().ToString(),
                VariantId = Guid.NewGuid().ToString(),
                Quantity = "1",
                IdempotencyKey = Guid.NewGuid().ToString()
            }, headers: Authenticated(tenantId)));

        Assert.Equal(StatusCode.PermissionDenied, exception.StatusCode);
        Assert.Equal("Permission denied.", exception.Status.Detail);
        Assert.Equal(0, probe.HandlerInvocationCount);
        Assert.Equal(0, probe.BeginTransactionCount);
        Assert.Equal(0, probe.SaveChangesCount);
        await InventorySideEffectAssertions.AssertNoReceiveSideEffectsAsync(fixture, tenantId);
    }

    [Fact]
    public async Task GrantForAnotherTenantIsDeniedBeforeSideEffects()
    {
        var grantedTenantId = Guid.NewGuid();
        var operationTenantId = Guid.NewGuid();
        using var factory = CreateFactory(Grants(
            grantedTenantId,
            InventoryPermissions.StockReceive));
        var probe = factory.Probe;
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.ReceiveStockAsync(new ReceiveStockRequest
            {
                WarehouseId = Guid.NewGuid().ToString(),
                VariantId = Guid.NewGuid().ToString(),
                Quantity = "1",
                IdempotencyKey = Guid.NewGuid().ToString()
            }, headers: Authenticated(operationTenantId)));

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
    public async Task SystemActorIsDeniedBeforeSideEffects()
    {
        var tenantId = Guid.NewGuid();
        var systemActor = new ActorIdentity(ActorKind.System, "integration-test-system");
        using var factory = CreateFactory(Grants(
            systemActor,
            tenantId,
            InventoryPermissions.StockReceive));
        var probe = factory.Probe;
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.ReceiveStockAsync(new ReceiveStockRequest
            {
                WarehouseId = Guid.NewGuid().ToString(),
                VariantId = Guid.NewGuid().ToString(),
                Quantity = "1",
                IdempotencyKey = Guid.NewGuid().ToString()
            }, headers: Authenticated(
                tenantId,
                actorKind: "system",
                subject: "integration-test-system")));

        Assert.Equal(StatusCode.PermissionDenied, exception.StatusCode);
        Assert.Equal("Permission denied.", exception.Status.Detail);
        Assert.Equal(0, probe.HandlerInvocationCount);
        Assert.Equal(0, probe.BeginTransactionCount);
        Assert.Equal(0, probe.SaveChangesCount);
        await InventorySideEffectAssertions.AssertNoReceiveSideEffectsAsync(fixture, tenantId);
    }

    [Fact]
    public async Task ServiceActorWithExplicitGrantCanPerformOperation()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var serviceActor = new ActorIdentity(ActorKind.Service, "integration-test-service");
        using var factory = CreateFactory(Grants(
            serviceActor,
            tenantId,
            InventoryPermissions.StockReceive));
        var probe = factory.Probe;
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var received = await client.ReceiveStockAsync(new ReceiveStockRequest
        {
            WarehouseId = warehouseId.ToString(),
            VariantId = variantId.ToString(),
            Quantity = "4",
            IdempotencyKey = Guid.NewGuid().ToString()
        }, headers: Authenticated(
            tenantId,
            actorKind: "service",
            subject: "integration-test-service"));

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
    public async Task UnexpectedHandlerExceptionMapsToInternalWithoutLeakingDetails()
    {
        var tenantId = Guid.NewGuid();
        using var factory = CreateFactory(Grants(
            tenantId,
            InventoryPermissions.StockReceive));
        factory.Probe.ThrowUnexpectedHandlerException = true;
        var probe = factory.Probe;
        using var channel = CreateChannel(factory);
        var client = new InventoryService.InventoryServiceClient(channel);

        var exception = await Assert.ThrowsAsync<RpcException>(async () =>
            await client.ReceiveStockAsync(new ReceiveStockRequest
            {
                WarehouseId = Guid.NewGuid().ToString(),
                VariantId = Guid.NewGuid().ToString(),
                Quantity = "1",
                IdempotencyKey = Guid.NewGuid().ToString()
            }, headers: Authenticated(tenantId)));

        Assert.Equal(StatusCode.Internal, exception.StatusCode);
        Assert.Equal("Inventory operation failed.", exception.Status.Detail);
        Assert.DoesNotContain("sensitive", exception.Status.Detail);
        Assert.Equal(1, probe.HandlerInvocationCount);
        Assert.Equal(0, probe.BeginTransactionCount);
        Assert.Equal(0, probe.SaveChangesCount);
        await InventorySideEffectAssertions.AssertNoReceiveSideEffectsAsync(fixture, tenantId);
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
    public void DevelopmentStartupFailsWithMultiplePermissionResolvers()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            additionalPermissionResolver: new DevelopmentPermissionResolver(
                Array.Empty<InventoryGrant>()));

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(
            "Inventory authorization requires exactly one IPermissionResolver for environment 'Development'.",
            exception.ToString());
    }

    [Fact]
    public void DevelopmentStartupFailsWithInvalidAuthorizationOptions()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            authorizationOptions: new InventoryAuthorizationOptions
            {
                Timeout = TimeSpan.Zero
            });

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(
            "Inventory authorization timeout must be greater than zero.",
            exception.ToString());
    }

    [Fact]
    public void ValidJwtConfigurationExplicitlySetsTokenValidationOptions()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            production: false,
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

    [Fact]
    public void ProductionStartupFailsWithoutPermissionResolver()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            production: true,
            authority: "https://identity.example.test",
            audience: "inventory-api");

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(
            "Inventory authorization requires exactly one IPermissionResolver for environment 'Production'.",
            exception.ToString());
    }

    [Fact]
    public void ProductionStartupRejectsDevelopmentResolver()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            production: true,
            authority: "https://identity.example.test",
            audience: "inventory-api",
            grants: Array.Empty<InventoryGrant>());

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(
            "Inventory authorization authority 'Development' is not accepted in environment 'Production'.",
            exception.ToString());
    }

    [Fact]
    public void StagingStartupFailsWithoutTrustedResolver()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            authority: "https://identity.example.test",
            audience: "inventory-api",
            environment: "Staging");

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(
            "Inventory authorization requires exactly one IPermissionResolver for environment 'Other'.",
            exception.ToString());
    }

    [Fact]
    public void StagingStartupRejectsDevelopmentResolver()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            authority: "https://identity.example.test",
            audience: "inventory-api",
            environment: "Staging",
            grants: Array.Empty<InventoryGrant>());

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(
            "Inventory authorization authority 'Development' is not accepted in environment 'Other'.",
            exception.ToString());
    }

    [Fact]
    public void IntegrationTestStartupRejectsDevelopmentResolver()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            authority: "https://identity.example.test",
            audience: "inventory-api",
            environment: "IntegrationTest",
            grants: Array.Empty<InventoryGrant>());

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(
            "Inventory authorization authority 'Development' is not accepted in environment 'IntegrationTest'.",
            exception.ToString());
    }

    [Fact]
    public void IntegrationTestStartupAcceptsTestResolver()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            authority: "https://identity.example.test",
            audience: "inventory-api",
            environment: "IntegrationTest",
            permissionResolver: new TestPermissionResolver(Array.Empty<InventoryGrant>()));

        using var client = factory.CreateClient();

        Assert.NotNull(client);
        var resolver = factory.Services.GetRequiredService<IPermissionResolver>();
        Assert.Equal(AuthorizationAuthorityKind.Test, resolver.AuthorityKind);
    }

    [Fact]
    public void IntegrationTestStartupFailsWithoutPermissionResolver()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            authority: "https://identity.example.test",
            audience: "inventory-api",
            environment: "IntegrationTest");

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(
            "Inventory authorization requires exactly one IPermissionResolver for environment 'IntegrationTest'.",
            exception.ToString());
    }

    [Fact]
    public void ProductionStartupRejectsTestResolver()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            production: true,
            authority: "https://identity.example.test",
            audience: "inventory-api",
            permissionResolver: new TestPermissionResolver(Array.Empty<InventoryGrant>()));

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(
            "Inventory authorization authority 'Test' is not accepted in environment 'Production'.",
            exception.ToString());
    }

    [Fact]
    public void StagingStartupRejectsTestResolver()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            authority: "https://identity.example.test",
            audience: "inventory-api",
            environment: "Staging",
            permissionResolver: new TestPermissionResolver(Array.Empty<InventoryGrant>()));

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(
            "Inventory authorization authority 'Test' is not accepted in environment 'Other'.",
            exception.ToString());
    }

    [Fact]
    public void UnknownEnvironmentFailsStartup()
    {
        using var factory = new InventoryApiFactory(
            fixture.ConnectionString,
            authority: "https://identity.example.test",
            audience: "inventory-api",
            environment: "Unknown");

        var exception = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains(
            "Host environment 'Unknown' is not supported for inventory authorization.",
            exception.ToString());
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

    internal InventoryApiFactory CreateFactory(params InventoryGrant[] grants)
    {
        using (var context = fixture.CreateDbContext(Guid.NewGuid()))
        {
            context.Database.Migrate();
        }

        return new InventoryApiFactory(
            fixture.ConnectionString,
            grants: grants.Length == 0 ? null : grants);
    }

    private static InventoryGrant[] Grants(Guid tenantId, params string[] permissions) =>
        Grants(TestUser, tenantId, permissions);

    private static InventoryGrant[] Grants(
        ActorIdentity actor,
        Guid tenantId,
        params string[] permissions) =>
        permissions
            .Select(permission => new InventoryGrant(actor, tenantId, permission))
            .ToArray();

    internal static GrpcChannel CreateChannel(InventoryApiFactory factory) =>
        GrpcChannel.ForAddress("http://localhost", new GrpcChannelOptions
        {
            HttpHandler = factory.Server.CreateHandler()
        });

    private sealed class CountingDevelopmentPermissionResolver : IPermissionResolver
    {
        private readonly DevelopmentPermissionResolver _inner;

        public CountingDevelopmentPermissionResolver(IEnumerable<InventoryGrant> grants)
        {
            _inner = new DevelopmentPermissionResolver(grants);
        }

        public int CallCount { get; private set; }

        public AuthorizationAuthorityKind AuthorityKind => _inner.AuthorityKind;

        public Task<PermissionResolution> ResolveAsync(
            ActorIdentity actor,
            Guid tenantId,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return _inner.ResolveAsync(actor, tenantId, cancellationToken);
        }
    }

    internal static Metadata Authenticated(
        Guid? tenantId,
        string? actorKind = "user",
        string? subject = "integration-test-user",
        bool duplicateActorKind = false,
        bool duplicateSubject = false,
        string? tenantMode = null)
    {
        var headers = new Metadata
        {
            new Metadata.Entry("x-test-authenticated", "true")
        };

        if (tenantId.HasValue)
        {
            headers.Add(new Metadata.Entry("x-test-tenant", tenantId.Value.ToString()));
        }

        if (tenantMode is not null)
        {
            headers.Add(new Metadata.Entry("x-test-tenant-mode", tenantMode));
        }

        if (actorKind is null)
        {
            headers.Add(new Metadata.Entry("x-test-actor-kind", "__omit__"));
        }
        else if (duplicateActorKind)
        {
            headers.Add(new Metadata.Entry("x-test-actor-kind", "__duplicate__"));
        }
        else
        {
            headers.Add(new Metadata.Entry("x-test-actor-kind", actorKind));
        }

        if (subject is null)
        {
            headers.Add(new Metadata.Entry("x-test-subject", "__omit__"));
        }
        else if (duplicateSubject)
        {
            headers.Add(new Metadata.Entry("x-test-subject", "__duplicate__"));
        }
        else
        {
            headers.Add(new Metadata.Entry("x-test-subject", subject));
        }

        return headers;
    }

    internal sealed class InventoryApiFactory(
        string connectionString,
        bool production = false,
        string? authority = null,
        string? audience = null,
        IEnumerable<InventoryGrant>? grants = null,
        string? environment = null,
        IPermissionResolver? permissionResolver = null,
        IPermissionResolver? additionalPermissionResolver = null,
        InventoryAuthorizationOptions? authorizationOptions = null) : WebApplicationFactory<Program>
    {
        private readonly AuthorizationPipelineProbe probe = new();

        public AuthorizationPipelineProbe Probe => probe;

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            if (environment is not null)
            {
                builder.UseEnvironment(environment);
            }
            else if (production)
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

                services.AddAuthorizationPipelineProbe(probe);

                if (authorizationOptions is not null)
                {
                    services.RemoveAll<InventoryAuthorizationOptions>();
                    services.AddSingleton(authorizationOptions);
                }

                if (permissionResolver is not null)
                {
                    services.RemoveAll<IPermissionResolver>();
                    services.AddSingleton(permissionResolver);
                }
                else if (grants is not null)
                {
                    services.RemoveAll<IPermissionResolver>();
                    services.AddSingleton<IPermissionResolver>(
                        new DevelopmentPermissionResolver(grants));
                }

                if (additionalPermissionResolver is not null)
                {
                    services.AddSingleton(additionalPermissionResolver);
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

            var claims = new List<Claim>();

            var actorKindHeader = Request.Headers["X-Test-Actor-Kind"].ToString();
            if (!string.Equals(actorKindHeader, "__omit__", StringComparison.Ordinal))
            {
                if (string.Equals(actorKindHeader, "__duplicate__", StringComparison.Ordinal))
                {
                    claims.Add(new Claim("actor_kind", "user"));
                    claims.Add(new Claim("actor_kind", "service"));
                }
                else
                {
                    var actorKind = string.IsNullOrEmpty(actorKindHeader)
                        ? "user"
                        : actorKindHeader;
                    claims.Add(new Claim("actor_kind", actorKind));
                }
            }

            var subjectHeader = Request.Headers["X-Test-Subject"].ToString();
            if (!string.Equals(subjectHeader, "__omit__", StringComparison.Ordinal))
            {
                if (string.Equals(subjectHeader, "__duplicate__", StringComparison.Ordinal))
                {
                    claims.Add(new Claim(ClaimTypes.NameIdentifier, "integration-test-user"));
                    claims.Add(new Claim(ClaimTypes.NameIdentifier, "integration-test-user-2"));
                }
                else
                {
                    var subject = string.IsNullOrEmpty(subjectHeader)
                        ? "integration-test-user"
                        : subjectHeader;
                    claims.Add(new Claim(ClaimTypes.NameIdentifier, subject));
                }
            }

            var tenantMode = Request.Headers["X-Test-Tenant-Mode"].ToString();
            if (string.Equals(tenantMode, "empty", StringComparison.Ordinal))
            {
                claims.Add(new Claim("tenant_id", string.Empty));
            }
            else if (string.Equals(tenantMode, "whitespace", StringComparison.Ordinal))
            {
                claims.Add(new Claim("tenant_id", "   "));
            }
            else if (string.Equals(tenantMode, "malformed", StringComparison.Ordinal))
            {
                claims.Add(new Claim("tenant_id", "not-a-guid"));
            }
            else if (string.Equals(tenantMode, "duplicate-identical", StringComparison.Ordinal))
            {
                var value = Request.Headers.TryGetValue("X-Test-Tenant", out var duplicateTenant)
                    ? duplicateTenant.ToString()
                    : Guid.Empty.ToString();
                claims.Add(new Claim("tenant_id", value));
                claims.Add(new Claim("tenant_id", value));
            }
            else if (string.Equals(tenantMode, "duplicate-conflicting", StringComparison.Ordinal))
            {
                var value = Request.Headers.TryGetValue("X-Test-Tenant", out var conflictingTenant)
                    ? conflictingTenant.ToString()
                    : Guid.Empty.ToString();
                claims.Add(new Claim("tenant_id", value));
                claims.Add(new Claim("tenant_id", Guid.NewGuid().ToString()));
            }
            else if (string.Equals(tenantMode, "whitespace-padded", StringComparison.Ordinal))
            {
                var value = Request.Headers.TryGetValue("X-Test-Tenant", out var paddedTenant)
                    ? paddedTenant.ToString()
                    : Guid.Empty.ToString();
                claims.Add(new Claim("tenant_id", $" {value} "));
            }
            else if (Request.Headers.TryGetValue("X-Test-Tenant", out var tenantClaim))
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
