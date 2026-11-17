using MediatR;
using nShop.Inventory.Application.Outcomes;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Application.Commands;

public sealed record AdjustStockCommand(
    Guid WarehouseId,
    Guid VariantId,
    decimal QuantityChange,
    Guid IdempotencyKey,
    Guid? ReferenceId = null) : IRequest<InventoryResult<StockBalance>>;
