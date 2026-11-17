using Microsoft.EntityFrameworkCore;
using nShop.Core.IntegrationEvent;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Infrastructure.Persistence;

namespace nShop.Inventory.Infrastructure.Persistence.Repositories;

public sealed class OutboxMessageRepository(InventoryDbContext dbContext) : IOutboxMessageRepository
{
    public Task AddAsync(IIntegrationEvent integrationEvent, CancellationToken cancellationToken) =>
        dbContext.OutboxMessages.AddAsync(OutboxMessage.Create(integrationEvent), cancellationToken).AsTask();

    public async Task<IReadOnlyList<OutboxMessage>> ClaimUnpublishedAsync(
        int batchSize,
        Guid leaseId,
        TimeSpan leaseDuration,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (batchSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(batchSize));
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var messages = await dbContext.OutboxMessages
            .FromSqlInterpolated($"""
                SELECT * FROM outbox_messages
                WHERE published_at IS NULL
                  AND dead_lettered_at IS NULL
                  AND (next_attempt_at IS NULL OR next_attempt_at <= {now})
                  AND (lease_until IS NULL OR lease_until <= {now})
                ORDER BY created_at
                LIMIT {batchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);

        foreach (var message in messages)
        {
            message.Claim(leaseId, now.Add(leaseDuration));
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return messages;
    }

    public async Task<bool> MarkPublishedAsync(
        Guid messageId,
        Guid leaseId,
        DateTimeOffset publishedAt,
        CancellationToken cancellationToken)
    {
        var updated = await dbContext.OutboxMessages
            .Where(message =>
                message.MessageId == messageId &&
                message.LeaseId == leaseId &&
                message.PublishedAt == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(message => message.PublishedAt, publishedAt)
                .SetProperty(message => message.LeaseId, (Guid?)null)
                .SetProperty(message => message.LeaseUntil, (DateTimeOffset?)null)
                .SetProperty(message => message.NextAttemptAt, (DateTimeOffset?)null)
                .SetProperty(message => message.LastError, (string?)null),
                cancellationToken);
        return updated == 1;
    }

    public async Task<bool> RecordFailureAsync(
        Guid messageId,
        Guid leaseId,
        DateTimeOffset failedAt,
        DateTimeOffset? nextAttemptAt,
        string error,
        bool quarantine,
        CancellationToken cancellationToken)
    {
        var storedError = error[..Math.Min(error.Length, 2000)];
        var updated = await dbContext.OutboxMessages
            .Where(message =>
                message.MessageId == messageId &&
                message.LeaseId == leaseId &&
                message.PublishedAt == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(message => message.AttemptCount, message => message.AttemptCount + 1)
                .SetProperty(message => message.NextAttemptAt, nextAttemptAt)
                .SetProperty(
                    message => message.DeadLetteredAt,
                    quarantine ? failedAt : (DateTimeOffset?)null)
                .SetProperty(message => message.LastError, storedError)
                .SetProperty(message => message.LeaseId, (Guid?)null)
                .SetProperty(message => message.LeaseUntil, (DateTimeOffset?)null),
                cancellationToken);
        return updated == 1;
    }

    public async Task<OutboxMetricsSnapshot> GetMetricsSnapshotAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var snapshot = await dbContext.OutboxMessages
            .GroupBy(_ => 1)
            .Select(messages => new OutboxMetricsSnapshot(
                messages.Count(message =>
                    message.PublishedAt == null && message.DeadLetteredAt == null),
                messages
                    .Where(message =>
                        message.PublishedAt == null && message.DeadLetteredAt == null)
                    .Min(message => (DateTimeOffset?)message.CreatedAt),
                messages.Count(message => message.DeadLetteredAt != null),
                0))
            .SingleOrDefaultAsync(cancellationToken);

        return snapshot is null
            ? new OutboxMetricsSnapshot(0, null, 0)
            : snapshot with
            {
                OldestPendingAgeSeconds = snapshot.OldestPendingCreatedAt is { } createdAt
                    ? Math.Max(0, (now - createdAt).TotalSeconds)
                    : 0
            };
    }
}
