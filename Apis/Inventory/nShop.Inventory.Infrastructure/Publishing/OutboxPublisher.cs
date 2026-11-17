using System.Text.Json;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using nShop.Core.IntegrationEvent;
using nShop.Inventory.Infrastructure.Persistence;
using nShop.Inventory.Infrastructure.Persistence.Repositories;

namespace nShop.Inventory.Infrastructure.Publishing;

public sealed class OutboxPublisher(
    OutboxMessageRepository outbox,
    IEventBus eventBus,
    ILogger<OutboxPublisher> logger)
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(1);
    // A one-message claim avoids aging later messages while a batch is published sequentially.
    private const int BatchSize = 1;
    public const int MaximumAttempts = 10;

    public async Task<int> PublishBatchAsync(CancellationToken cancellationToken)
    {
        var leaseId = Guid.NewGuid();
        var messages = await outbox.ClaimUnpublishedAsync(
            BatchSize,
            leaseId,
            LeaseDuration,
            DateTimeOffset.UtcNow,
            cancellationToken);

        foreach (var message in messages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IIntegrationEvent integrationEvent;
            try
            {
                integrationEvent = InventoryIntegrationEventDeserializer.Deserialize(
                    message.EventType,
                    message.Payload);
            }
            catch (Exception exception) when (
                exception is JsonException or UnsupportedIntegrationEventException)
            {
                var recordedFailure = await RecordFailureAsync(
                    message,
                    leaseId,
                    exception,
                    quarantine: true,
                    cancellationToken);
                if (recordedFailure)
                {
                    OutboxMetrics.RecordQuarantined();
                    logger.LogCritical(
                        exception,
                        "Outbox event {EventType} with message {MessageId} was quarantined because its stored contract is invalid",
                        message.EventType,
                        message.MessageId);
                }

                continue;
            }

            var timer = Stopwatch.StartNew();
            try
            {
                await eventBus.PublishAsync(integrationEvent, cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                timer.Stop();
                OutboxMetrics.RecordProcessingDuration(timer.Elapsed.TotalMilliseconds);
                OutboxMetrics.RecordFailure();
                var quarantine = message.AttemptCount + 1 >= MaximumAttempts;
                var recordedFailure = await RecordFailureAsync(
                    message,
                    leaseId,
                    exception,
                    quarantine,
                    cancellationToken);
                logger.LogError(
                    exception,
                    "Failed to publish Inventory outbox event {EventType} with message {MessageId}; attempt {AttemptCount} of {MaximumAttempts}",
                    message.EventType,
                    message.MessageId,
                    message.AttemptCount + 1,
                    MaximumAttempts);
                if (!recordedFailure)
                {
                    logger.LogWarning(
                        "Failed publication for outbox event {EventType} with message {MessageId} could not be recorded because its lease is no longer current",
                        message.EventType,
                        message.MessageId);
                }
                else if (quarantine)
                {
                    OutboxMetrics.RecordQuarantined();
                    logger.LogCritical(
                        "Outbox event {EventType} with message {MessageId} was quarantined after {AttemptCount} attempts",
                        message.EventType,
                        message.MessageId,
                        message.AttemptCount + 1);
                }

                continue;
            }

            timer.Stop();
            OutboxMetrics.RecordProcessingDuration(timer.Elapsed.TotalMilliseconds);
            OutboxMetrics.RecordPublished();

            var markedPublished = await outbox.MarkPublishedAsync(
                message.MessageId,
                leaseId,
                DateTimeOffset.UtcNow,
                cancellationToken);
            if (!markedPublished)
            {
                logger.LogWarning(
                    "Outbox event {EventType} with message {MessageId} was published but its lease is no longer current",
                    message.EventType,
                    message.MessageId);
            }
        }

        OutboxMetrics.UpdateQueueState(await outbox.GetMetricsSnapshotAsync(
            DateTimeOffset.UtcNow,
            cancellationToken));
        return messages.Count;
    }

    private async Task<bool> RecordFailureAsync(
        OutboxMessage message,
        Guid leaseId,
        Exception exception,
        bool quarantine,
        CancellationToken cancellationToken)
    {
        var failedAt = DateTimeOffset.UtcNow;
        var backoffSeconds = Math.Min(300, Math.Pow(2, message.AttemptCount));
        DateTimeOffset? nextAttemptAt = quarantine
            ? null
            : failedAt.AddSeconds(backoffSeconds);
        var recorded = await outbox.RecordFailureAsync(
            message.MessageId,
            leaseId,
            failedAt,
            nextAttemptAt,
            exception.Message,
            quarantine,
            cancellationToken);
        if (!quarantine && recorded)
        {
            OutboxMetrics.RecordRetry();
        }

        return recorded;
    }
}
