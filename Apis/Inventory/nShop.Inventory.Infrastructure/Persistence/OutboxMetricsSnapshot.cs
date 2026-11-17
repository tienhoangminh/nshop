namespace nShop.Inventory.Infrastructure.Persistence;

public sealed record OutboxMetricsSnapshot(
    int PendingCount,
    DateTimeOffset? OldestPendingCreatedAt,
    int QuarantinedCount,
    double OldestPendingAgeSeconds = 0);
