using nShop.Inventory.Domain;

namespace nShop.Inventory.Application.Abstractions;

public interface IStockReservationRepository
{
    Task<StockReservation?> GetAsync(
        Guid tenantId,
        Guid reservationId,
        CancellationToken cancellationToken);

    Task<StockReservation?> GetForUpdateAsync(
        Guid tenantId,
        Guid reservationId,
        CancellationToken cancellationToken);

    Task<StockReservation?> GetByRequestIdAsync(
        Guid tenantId,
        Guid reservationRequestId,
        CancellationToken cancellationToken);

    Task AcquireRequestLockAsync(
        Guid tenantId,
        Guid reservationRequestId,
        CancellationToken cancellationToken);

    Task AddAsync(StockReservation reservation, CancellationToken cancellationToken);

    Task UpdateAsync(StockReservation reservation, CancellationToken cancellationToken);
}
