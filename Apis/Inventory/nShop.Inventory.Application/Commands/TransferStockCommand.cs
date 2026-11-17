using MediatR;
using nShop.Inventory.Application.Outcomes;

namespace nShop.Inventory.Application.Commands;

public sealed record TransferStockCommand(
    Guid SourceWarehouseId,
    Guid DestinationWarehouseId,
    Guid VariantId,
    decimal Quantity,
    Guid TransferId,
    Guid IdempotencyKey) : IRequest<InventoryResult<StockTransferResult>>;

public sealed record StockTransferResult(
    Guid TransferId,
    Guid SourceWarehouseId,
    Guid DestinationWarehouseId);
