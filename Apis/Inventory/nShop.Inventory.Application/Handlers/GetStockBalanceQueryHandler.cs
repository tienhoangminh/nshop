using MediatR;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Application.Outcomes;
using nShop.Inventory.Application.Queries;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Application.Handlers;

public sealed class GetStockBalanceQueryHandler(
    IInventoryTenantContext tenantContext,
    IStockBalanceRepository balances)
    : InventoryHandler(tenantContext), IRequestHandler<GetStockBalanceQuery, InventoryResult<StockBalance>>
{
    public async Task<InventoryResult<StockBalance>> Handle(
        GetStockBalanceQuery query,
        CancellationToken cancellationToken)
    {
        if (!HasValidTenant)
        {
            return InvalidTenant<StockBalance>();
        }

        var balance = await balances.GetAsync(TenantId, query.WarehouseId, query.VariantId, cancellationToken);
        return balance is null
            ? InventoryResult<StockBalance>.Failure(InventoryError.StockNotFound)
            : InventoryResult<StockBalance>.Success(balance);
    }
}
