using MediatR;
using nShop.Inventory.Application.Outcomes;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Application.Commands;

public sealed record ReturnStockCommand(
    Guid WarehouseId,
    Guid VariantId,
    decimal Quantity,
    Guid IdempotencyKey,
    Guid? ReferenceId = null) : IRequest<InventoryResult<StockBalance>>;
