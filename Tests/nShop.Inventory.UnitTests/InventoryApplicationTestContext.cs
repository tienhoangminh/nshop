using nShop.Inventory.Application.Abstractions;
using nShop.Core.IntegrationEvent;
using nShop.Inventory.Domain;

namespace nShop.Inventory.UnitTests;

internal sealed class InventoryApplicationTestContext(Guid tenantId) : IInventoryTenantContext
{
    public Guid TenantId { get; set; } = tenantId;
    public InMemoryStockBalanceRepository Balances { get; } = new();
    public InMemoryStockReservationRepository Reservations { get; } = new();
    public InMemoryStockMovementRepository Movements { get; } = new();
    public InMemoryOutboxMessageRepository Outbox { get; } = new();
    public InMemoryInventoryOperationRequestRepository OperationRequests { get; } = new();
    public TestUnitOfWork UnitOfWork { get; } = new();

    internal sealed class InMemoryStockBalanceRepository : IStockBalanceRepository
    {
        private readonly Dictionary<(Guid TenantId, Guid WarehouseId, Guid VariantId), StockBalance> _balances = [];

        public Task<StockBalance?> GetAsync(
            Guid tenantId,
            Guid warehouseId,
            Guid variantId,
            CancellationToken cancellationToken)
        {
            _balances.TryGetValue((tenantId, warehouseId, variantId), out var balance);
            return Task.FromResult(balance);
        }

        public Task<StockBalance?> GetForUpdateAsync(
            Guid tenantId,
            Guid warehouseId,
            Guid variantId,
            CancellationToken cancellationToken) =>
            GetAsync(tenantId, warehouseId, variantId, cancellationToken);

        public Task AcquireLockAsync(
            Guid tenantId,
            Guid warehouseId,
            Guid variantId,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task AddAsync(StockBalance balance, CancellationToken cancellationToken)
        {
            _balances.Add((balance.TenantId, balance.WarehouseId, balance.VariantId), balance);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(StockBalance balance, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public void Seed(StockBalance balance) =>
            _balances.Add((balance.TenantId, balance.WarehouseId, balance.VariantId), balance);
    }

    internal sealed class InMemoryStockReservationRepository : IStockReservationRepository
    {
        private readonly Dictionary<(Guid TenantId, Guid ReservationId), StockReservation> _reservations = [];

        public Task<StockReservation?> GetAsync(
            Guid tenantId,
            Guid reservationId,
            CancellationToken cancellationToken)
        {
            _reservations.TryGetValue((tenantId, reservationId), out var reservation);
            return Task.FromResult(reservation);
        }

        public Task<StockReservation?> GetForUpdateAsync(
            Guid tenantId,
            Guid reservationId,
            CancellationToken cancellationToken) =>
            GetAsync(tenantId, reservationId, cancellationToken);

        public Task<StockReservation?> GetByRequestIdAsync(
            Guid tenantId,
            Guid reservationRequestId,
            CancellationToken cancellationToken) =>
            Task.FromResult(_reservations.Values.FirstOrDefault(reservation =>
                reservation.TenantId == tenantId &&
                reservation.ReservationRequestId == reservationRequestId));

        public Task AcquireRequestLockAsync(
            Guid tenantId,
            Guid reservationRequestId,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task AddAsync(StockReservation reservation, CancellationToken cancellationToken)
        {
            _reservations.Add((reservation.TenantId, reservation.Id), reservation);
            return Task.CompletedTask;
        }

        public Task UpdateAsync(StockReservation reservation, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public void Seed(StockReservation reservation) =>
            _reservations.Add((reservation.TenantId, reservation.Id), reservation);
    }

    internal sealed class InMemoryStockMovementRepository : IStockMovementRepository
    {
        public List<StockMovement> Items { get; } = [];

        public Task AddAsync(StockMovement movement, CancellationToken cancellationToken)
        {
            Items.Add(movement);
            return Task.CompletedTask;
        }
    }

    internal sealed class InMemoryOutboxMessageRepository : IOutboxMessageRepository
    {
        public List<IIntegrationEvent> Items { get; } = [];

        public Task AddAsync(IIntegrationEvent integrationEvent, CancellationToken cancellationToken)
        {
            Items.Add(integrationEvent);
            return Task.CompletedTask;
        }
    }

    internal sealed class InMemoryInventoryOperationRequestRepository : IInventoryOperationRequestRepository
    {
        private readonly Dictionary<(Guid TenantId, string OperationType, Guid IdempotencyKey), InventoryOperationRequest>
            _requests = [];

        public int Count => _requests.Count;

        public Task AcquireLockAsync(
            Guid tenantId,
            string operationType,
            Guid idempotencyKey,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task<InventoryOperationRequest?> GetAsync(
            Guid tenantId,
            string operationType,
            Guid idempotencyKey,
            CancellationToken cancellationToken)
        {
            _requests.TryGetValue((tenantId, operationType, idempotencyKey), out var request);
            return Task.FromResult(request);
        }

        public Task AddAsync(InventoryOperationRequest request, CancellationToken cancellationToken)
        {
            _requests.Add((request.TenantId, request.OperationType, request.IdempotencyKey), request);
            return Task.CompletedTask;
        }
    }

    internal sealed class TestUnitOfWork : IInventoryUnitOfWork
    {
        public int SaveCount { get; private set; }

        public Task SaveChangesAsync(CancellationToken cancellationToken)
        {
            SaveCount++;
            return Task.CompletedTask;
        }

        public Task<IInventoryTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IInventoryTransaction>(new TestTransaction());
    }

    private sealed class TestTransaction : IInventoryTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
