using System.Globalization;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using MediatR;
using nShop.Inventory.Application.Authorization;
using nShop.Inventory.Application.Commands;
using nShop.Inventory.Application.Outcomes;
using nShop.Inventory.Application.Queries;
using nShop.Inventory.Domain;
using DomainReservationStatus = nShop.Inventory.Domain.StockReservationStatus;
using ProtoReservationStatus = nShop.Inventory.Api.StockReservationStatus;

namespace nShop.Inventory.Api;

public sealed class InventoryGrpcService(
    ISender sender,
    ILogger<InventoryGrpcService> logger) : InventoryService.InventoryServiceBase
{
    public override Task<StockBalanceResponse> GetStockBalance(
        GetStockBalanceRequest request,
        ServerCallContext context) =>
        ExecuteAsync(async () =>
        {
            var result = await sender.Send(
                new GetStockBalanceQuery(
                    ParseGuid(request.WarehouseId, nameof(request.WarehouseId)),
                    ParseGuid(request.VariantId, nameof(request.VariantId))),
                context.CancellationToken);
            return ToBalanceResponse(RequireResult(result));
        });

    public override Task<StockReservationResponse> ReserveStock(
        ReserveStockRequest request,
        ServerCallContext context) =>
        ExecuteAsync(async () =>
        {
            var result = await sender.Send(
                new ReserveStockCommand(
                    ParseGuid(request.ReservationRequestId, nameof(request.ReservationRequestId)),
                    ParseGuid(request.WarehouseId, nameof(request.WarehouseId)),
                    ParseGuid(request.VariantId, nameof(request.VariantId)),
                    ParseQuantity(request.Quantity, nameof(request.Quantity))),
                context.CancellationToken);
            return ToReservationResponse(RequireResult(result));
        });

    public override Task<StockReservationResponse> GetStockReservation(
        GetStockReservationRequest request,
        ServerCallContext context) =>
        ExecuteAsync(async () =>
        {
            var result = await sender.Send(
                new GetStockReservationQuery(ParseGuid(request.ReservationId, nameof(request.ReservationId))),
                context.CancellationToken);
            return ToReservationResponse(RequireResult(result));
        });

    public override Task<StockReservationResponse> ReleaseStockReservation(
        ReleaseStockReservationRequest request,
        ServerCallContext context) =>
        ExecuteAsync(async () =>
        {
            var result = await sender.Send(
                new ReleaseStockReservationCommand(
                    ParseGuid(request.ReservationId, nameof(request.ReservationId))),
                context.CancellationToken);
            return ToReservationResponse(RequireResult(result));
        });

    public override Task<StockReservationResponse> FulfillStockReservation(
        FulfillStockReservationRequest request,
        ServerCallContext context) =>
        ExecuteAsync(async () =>
        {
            var result = await sender.Send(
                new FulfillStockReservationCommand(
                    ParseGuid(request.ReservationId, nameof(request.ReservationId))),
                context.CancellationToken);
            return ToReservationResponse(RequireResult(result));
        });

    public override Task<StockBalanceResponse> ReceiveStock(
        ReceiveStockRequest request,
        ServerCallContext context) =>
        ExecuteAsync(async () =>
        {
            var result = await sender.Send(
                new ReceiveStockCommand(
                    ParseGuid(request.WarehouseId, nameof(request.WarehouseId)),
                    ParseGuid(request.VariantId, nameof(request.VariantId)),
                    ParseQuantity(request.Quantity, nameof(request.Quantity)),
                    ParseGuid(request.IdempotencyKey, nameof(request.IdempotencyKey)),
                    ParseOptionalGuid(request.ReferenceId, nameof(request.ReferenceId))),
                context.CancellationToken);
            return ToBalanceResponse(RequireResult(result));
        });

    public override Task<StockBalanceResponse> AdjustStock(
        AdjustStockRequest request,
        ServerCallContext context) =>
        ExecuteAsync(async () =>
        {
            var result = await sender.Send(
                new AdjustStockCommand(
                    ParseGuid(request.WarehouseId, nameof(request.WarehouseId)),
                    ParseGuid(request.VariantId, nameof(request.VariantId)),
                    ParseQuantity(request.QuantityChange, nameof(request.QuantityChange)),
                    ParseGuid(request.IdempotencyKey, nameof(request.IdempotencyKey)),
                    ParseOptionalGuid(request.ReferenceId, nameof(request.ReferenceId))),
                context.CancellationToken);
            return ToBalanceResponse(RequireResult(result));
        });

    public override Task<StockBalanceResponse> ReturnStock(
        ReturnStockRequest request,
        ServerCallContext context) =>
        ExecuteAsync(async () =>
        {
            var result = await sender.Send(
                new ReturnStockCommand(
                    ParseGuid(request.WarehouseId, nameof(request.WarehouseId)),
                    ParseGuid(request.VariantId, nameof(request.VariantId)),
                    ParseQuantity(request.Quantity, nameof(request.Quantity)),
                    ParseGuid(request.IdempotencyKey, nameof(request.IdempotencyKey)),
                    ParseOptionalGuid(request.ReferenceId, nameof(request.ReferenceId))),
                context.CancellationToken);
            return ToBalanceResponse(RequireResult(result));
        });

    public override Task<TransferStockResponse> TransferStock(
        TransferStockRequest request,
        ServerCallContext context) =>
        ExecuteAsync(async () =>
        {
            var result = await sender.Send(
                new TransferStockCommand(
                    ParseGuid(request.SourceWarehouseId, nameof(request.SourceWarehouseId)),
                    ParseGuid(request.DestinationWarehouseId, nameof(request.DestinationWarehouseId)),
                    ParseGuid(request.VariantId, nameof(request.VariantId)),
                    ParseQuantity(request.Quantity, nameof(request.Quantity)),
                    ParseGuid(request.TransferId, nameof(request.TransferId)),
                    ParseGuid(request.IdempotencyKey, nameof(request.IdempotencyKey))),
                context.CancellationToken);
            var transfer = RequireResult(result);
            return new TransferStockResponse
            {
                TransferId = transfer.TransferId.ToString(),
                SourceWarehouseId = transfer.SourceWarehouseId.ToString(),
                DestinationWarehouseId = transfer.DestinationWarehouseId.ToString()
            };
        });

    private async Task<TResponse> ExecuteAsync<TResponse>(Func<Task<TResponse>> operation)
    {
        try
        {
            return await operation();
        }
        catch (RpcException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InventoryAuthorizationException exception)
        {
            throw MapError(exception.Error);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Inventory gRPC operation failed");
            throw new RpcException(new Status(StatusCode.Internal, "Inventory operation failed."));
        }
    }

    private static T RequireResult<T>(InventoryResult<T> result)
    {
        if (result.IsSuccess && result.Value is not null)
        {
            return result.Value;
        }

        throw MapError(result.Error);
    }

    private static RpcException MapError(InventoryError? error) =>
        error switch
        {
            InventoryError.InvalidExecutionContext =>
                new RpcException(new Status(StatusCode.Unauthenticated, "Authentication context is invalid.")),
            InventoryError.InvalidTenantContext =>
                new RpcException(new Status(StatusCode.PermissionDenied, "Tenant context is unavailable.")),
            InventoryError.PermissionDenied =>
                new RpcException(new Status(StatusCode.PermissionDenied, "Permission denied.")),
            InventoryError.AuthorizationUnavailable =>
                new RpcException(new Status(StatusCode.Unavailable, "Authorization is unavailable.")),
            InventoryError.InvalidQuantity or
                InventoryError.InvalidReservationRequestId or
                InventoryError.InvalidIdempotencyKey or
                InventoryError.InvalidTransfer =>
                new RpcException(new Status(StatusCode.InvalidArgument, error?.ToString() ?? "Invalid request.")),
            InventoryError.StockNotFound or
                InventoryError.ReservationNotFound =>
                new RpcException(new Status(StatusCode.NotFound, error?.ToString() ?? "Resource not found.")),
            InventoryError.InsufficientAvailableQuantity or
                InventoryError.InvalidReservationState =>
                new RpcException(new Status(StatusCode.FailedPrecondition, error?.ToString() ?? "Operation is not allowed.")),
            InventoryError.IdempotencyConflict =>
                new RpcException(new Status(StatusCode.AlreadyExists, error?.ToString() ?? "Idempotency conflict.")),
            _ => new RpcException(new Status(StatusCode.Internal, "Inventory operation failed."))
        };

    private static Guid ParseGuid(string value, string field)
    {
        if (!Guid.TryParse(value, out var parsed) || parsed == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, $"{field} must be a non-empty UUID."));
        }

        return parsed;
    }

    private static Guid? ParseOptionalGuid(string value, string field)
    {
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        return ParseGuid(value, field);
    }

    private static decimal ParseQuantity(string value, string field)
    {
        if (!decimal.TryParse(
                value,
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out var quantity) ||
            !InventoryQuantity.IsValid(quantity))
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                $"{field} must be a decimal exactly representable at scale 3 and within the supported range."));
        }

        return quantity;
    }

    private static StockBalanceResponse ToBalanceResponse(StockBalance balance) =>
        new()
        {
            WarehouseId = balance.WarehouseId.ToString(),
            VariantId = balance.VariantId.ToString(),
            OnHandQuantity = FormatQuantity(balance.OnHandQuantity),
            ReservedQuantity = FormatQuantity(balance.ReservedQuantity),
            AvailableQuantity = FormatQuantity(balance.AvailableQuantity)
        };

    private static StockReservationResponse ToReservationResponse(StockReservation reservation)
    {
        var response = new StockReservationResponse
        {
            ReservationId = reservation.Id.ToString(),
            ReservationRequestId = reservation.ReservationRequestId.ToString(),
            WarehouseId = reservation.WarehouseId.ToString(),
            VariantId = reservation.VariantId.ToString(),
            Quantity = FormatQuantity(reservation.Quantity),
            Status = ToProtoStatus(reservation.Status),
            CreatedAt = Timestamp.FromDateTime(reservation.CreatedAt.UtcDateTime),
            UpdatedAt = Timestamp.FromDateTime(reservation.UpdatedAt.UtcDateTime)
        };
        if (reservation.ReleasedAt is { } releasedAt)
        {
            response.ReleasedAt = Timestamp.FromDateTime(releasedAt.UtcDateTime);
        }

        if (reservation.FulfilledAt is { } fulfilledAt)
        {
            response.FulfilledAt = Timestamp.FromDateTime(fulfilledAt.UtcDateTime);
        }

        return response;
    }

    private static ProtoReservationStatus ToProtoStatus(DomainReservationStatus status) =>
        status switch
        {
            DomainReservationStatus.Reserved => ProtoReservationStatus.Reserved,
            DomainReservationStatus.Released => ProtoReservationStatus.Released,
            DomainReservationStatus.Fulfilled => ProtoReservationStatus.Fulfilled,
            _ => ProtoReservationStatus.Unspecified
        };

    private static string FormatQuantity(decimal quantity) =>
        quantity.ToString("G29", CultureInfo.InvariantCulture);
}
