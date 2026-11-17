using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Application;

public static class OperationRequestFingerprint
{
    public const string ReceiveStock = "ReceiveStock";
    public const string AdjustStock = "AdjustStock";
    public const string ReturnStock = "ReturnStock";
    public const string TransferStock = "TransferStock";

    public static string Create(params string[] semanticFields)
    {
        var canonical = new StringBuilder();
        foreach (var field in semanticFields)
        {
            canonical.Append(field.Length.ToString(CultureInfo.InvariantCulture))
                .Append(':')
                .Append(field);
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())));
    }

    public static string GuidValue(Guid value) => value.ToString("N");

    public static string OptionalGuidValue(Guid? value) => value?.ToString("N") ?? "-";

    public static string DecimalValue(decimal value) => value.ToString("G29", CultureInfo.InvariantCulture);

    public static string BalanceResult(StockBalance balance) =>
        System.Text.Json.JsonSerializer.Serialize(new StockBalanceResultSnapshot(
            balance.WarehouseId,
            balance.VariantId,
            balance.OnHandQuantity,
            balance.ReservedQuantity));

    public static StockBalance RestoreBalance(string resultData, Guid tenantId)
    {
        var snapshot = System.Text.Json.JsonSerializer.Deserialize<StockBalanceResultSnapshot>(resultData)
                       ?? throw new InvalidOperationException("Stored idempotency result is invalid.");
        var balance = StockBalance.Create(
            tenantId,
            snapshot.WarehouseId,
            snapshot.VariantId,
            snapshot.OnHandQuantity);
        if (snapshot.ReservedQuantity > 0)
        {
            balance.Reserve(snapshot.ReservedQuantity);
        }

        return balance;
    }

    private sealed record StockBalanceResultSnapshot(
        Guid WarehouseId,
        Guid VariantId,
        decimal OnHandQuantity,
        decimal ReservedQuantity);
}
