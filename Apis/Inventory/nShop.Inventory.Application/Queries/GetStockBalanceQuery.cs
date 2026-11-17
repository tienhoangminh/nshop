using MediatR;
using nShop.Inventory.Application.Outcomes;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Application.Queries;

public sealed record GetStockBalanceQuery(
    Guid WarehouseId,
    Guid VariantId) : IRequest<InventoryResult<StockBalance>>;
