namespace nShop.Inventory.Application.Outcomes;

public sealed class InventoryResult<T>
{
    private InventoryResult(T? value, InventoryError? error)
    {
        Value = value;
        Error = error;
    }

    public bool IsSuccess => Error is null;
    public T? Value { get; }
    public InventoryError? Error { get; }

    public static InventoryResult<T> Success(T value) =>
        new(value ?? throw new ArgumentNullException(nameof(value)), null);

    public static InventoryResult<T> Failure(InventoryError error) =>
        new(default, error);
}
