namespace nShop.Inventory.Application.Authorization;

public static class InventoryPermissions
{
    public const string BalanceRead = "inventory.balance.read";
    public const string ReservationRead = "inventory.reservation.read";
    public const string ReservationReserve = "inventory.reservation.reserve";
    public const string ReservationRelease = "inventory.reservation.release";
    public const string ReservationFulfill = "inventory.reservation.fulfill";
    public const string StockReceive = "inventory.stock.receive";
    public const string StockAdjust = "inventory.stock.adjust";
    public const string StockReturn = "inventory.stock.return";
    public const string StockTransfer = "inventory.stock.transfer";

    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(
    [
        BalanceRead,
        ReservationRead,
        ReservationReserve,
        ReservationRelease,
        ReservationFulfill,
        StockReceive,
        StockAdjust,
        StockReturn,
        StockTransfer
    ]);

    public static bool IsDefined(string permission) =>
        All.Contains(permission, StringComparer.Ordinal);
}
