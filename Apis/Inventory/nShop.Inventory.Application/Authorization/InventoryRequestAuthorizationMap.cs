using System.Collections.ObjectModel;
using nShop.Inventory.Application.Commands;
using nShop.Inventory.Application.Queries;

namespace nShop.Inventory.Application.Authorization;

internal static class InventoryRequestAuthorizationMap
{
    private static readonly ReadOnlyDictionary<Type, string> PermissionsByRequest = new(
        new Dictionary<Type, string>
        {
            [typeof(GetStockBalanceQuery)] = InventoryPermissions.BalanceRead,
            [typeof(GetStockReservationQuery)] = InventoryPermissions.ReservationRead,
            [typeof(ReserveStockCommand)] = InventoryPermissions.ReservationReserve,
            [typeof(ReleaseStockReservationCommand)] = InventoryPermissions.ReservationRelease,
            [typeof(FulfillStockReservationCommand)] = InventoryPermissions.ReservationFulfill,
            [typeof(ReceiveStockCommand)] = InventoryPermissions.StockReceive,
            [typeof(AdjustStockCommand)] = InventoryPermissions.StockAdjust,
            [typeof(ReturnStockCommand)] = InventoryPermissions.StockReturn,
            [typeof(TransferStockCommand)] = InventoryPermissions.StockTransfer
        });

    internal static IReadOnlyDictionary<Type, string> Mappings => PermissionsByRequest;

    internal static bool TryGetPermission(Type requestType, out string? permission)
    {
        ArgumentNullException.ThrowIfNull(requestType);

        if (PermissionsByRequest.TryGetValue(requestType, out var mappedPermission))
        {
            permission = mappedPermission;
            return true;
        }

        permission = null;
        return false;
    }
}
