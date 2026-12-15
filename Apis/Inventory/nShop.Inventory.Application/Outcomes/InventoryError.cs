namespace nShop.Inventory.Application.Outcomes;

public enum InventoryError
{
    InvalidTenantContext,
    InvalidQuantity,
    InvalidReservationRequestId,
    InvalidIdempotencyKey,
    StockNotFound,
    InsufficientAvailableQuantity,
    ReservationNotFound,
    InvalidReservationState,
    IdempotencyConflict,
    InvalidTransfer,
    InvalidExecutionContext,
    PermissionDenied,
    AuthorizationUnavailable
}
