using Microsoft.EntityFrameworkCore;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Domain;

namespace nShop.Inventory.Infrastructure.Persistence.Repositories;

public sealed class StockReservationRepository(InventoryDbContext dbContext) : IStockReservationRepository
{
    public Task<StockReservation?> GetAsync(
        Guid tenantId,
        Guid reservationId,
        CancellationToken cancellationToken) =>
        dbContext.StockReservations.SingleOrDefaultAsync(
            reservation => reservation.TenantId == tenantId && reservation.Id == reservationId,
            cancellationToken);

    public Task<StockReservation?> GetForUpdateAsync(
        Guid tenantId,
        Guid reservationId,
        CancellationToken cancellationToken) =>
        dbContext.StockReservations
            .FromSqlInterpolated($"""
                SELECT * FROM stock_reservations
                WHERE tenant_id = {tenantId}
                  AND id = {reservationId}
                FOR UPDATE
                """)
            .SingleOrDefaultAsync(cancellationToken);

    public Task<StockReservation?> GetByRequestIdAsync(
        Guid tenantId,
        Guid reservationRequestId,
        CancellationToken cancellationToken) =>
        dbContext.StockReservations.SingleOrDefaultAsync(
            reservation =>
                reservation.TenantId == tenantId &&
                reservation.ReservationRequestId == reservationRequestId,
            cancellationToken);

    public async Task AcquireRequestLockAsync(
        Guid tenantId,
        Guid reservationRequestId,
        CancellationToken cancellationToken)
    {
        await dbContext.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtext({tenantId.ToString()}), hashtext({reservationRequestId.ToString()}))",
            cancellationToken);
    }

    public async Task AddAsync(StockReservation reservation, CancellationToken cancellationToken)
    {
        await dbContext.StockReservations.AddAsync(reservation, cancellationToken);
    }

    public Task UpdateAsync(StockReservation reservation, CancellationToken cancellationToken)
    {
        dbContext.StockReservations.Update(reservation);
        return Task.CompletedTask;
    }
}
