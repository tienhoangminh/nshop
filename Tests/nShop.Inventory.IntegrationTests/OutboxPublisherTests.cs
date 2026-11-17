using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using nShop.Core.IntegrationEvent;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Application.Commands;
using nShop.Inventory.Application.Handlers;
using nShop.Inventory.Application.IntegrationEvents;
using nShop.Inventory.Domain;
using nShop.Inventory.Infrastructure.Persistence;
using nShop.Inventory.Infrastructure.Persistence.Repositories;
using nShop.Inventory.Infrastructure.Publishing;

namespace nShop.Inventory.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class OutboxPublisherTests(PostgreSqlFixture fixture)
{
    [Fact]
    public async Task ReceiveStock_RollsBackBusinessChangesWhenOutboxInsertFails()
    {
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        await ClearOutbox(tenantId);

        await using (var setup = await CreateContext(tenantId))
        {
            await setup.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION inventory_test_fail_outbox() RETURNS trigger AS $$
                BEGIN
                    RAISE EXCEPTION 'injected outbox insert failure';
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;
                CREATE TRIGGER inventory_test_fail_outbox_insert
                BEFORE INSERT ON outbox_messages
                FOR EACH ROW EXECUTE FUNCTION inventory_test_fail_outbox();
                """);
        }

        try
        {
            await using var dbContext = await CreateContext(tenantId);
            var handler = new ReceiveStockCommandHandler(
                new TestTenantContext(tenantId),
                new StockBalanceRepository(dbContext),
                new StockMovementRepository(dbContext),
                new OutboxMessageRepository(dbContext),
                new InventoryOperationRequestRepository(dbContext),
                dbContext);

            await Assert.ThrowsAsync<DbUpdateException>(() => handler.Handle(
                new ReceiveStockCommand(warehouseId, variantId, 5, Guid.NewGuid()),
                CancellationToken.None));
        }
        finally
        {
            await using var cleanup = await CreateContext(tenantId);
            await cleanup.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS inventory_test_fail_outbox_insert ON outbox_messages;
                DROP FUNCTION IF EXISTS inventory_test_fail_outbox();
                """);
        }

        await using var verify = await CreateContext(tenantId);
        Assert.Empty(await verify.StockBalances.ToListAsync());
        Assert.Empty(await verify.StockMovements.ToListAsync());
        Assert.Empty(await verify.OutboxMessages.ToListAsync());
    }

    [Fact]
    public async Task CommittedOutboxMessageIsPublishedAfterPublisherRestart()
    {
        var tenantId = Guid.NewGuid();
        await ClearOutbox(tenantId);
        Guid messageId;

        await using (var committedContext = await CreateContext(tenantId))
        {
            var handler = new ReceiveStockCommandHandler(
                new TestTenantContext(tenantId),
                new StockBalanceRepository(committedContext),
                new StockMovementRepository(committedContext),
                new OutboxMessageRepository(committedContext),
                new InventoryOperationRequestRepository(committedContext),
                committedContext);
            var result = await handler.Handle(
                new ReceiveStockCommand(Guid.NewGuid(), Guid.NewGuid(), 4, Guid.NewGuid()),
                CancellationToken.None);
            Assert.True(result.IsSuccess);
            messageId = await committedContext.OutboxMessages
                .Select(message => message.MessageId)
                .SingleAsync();
            Assert.Single(await committedContext.StockMovements.ToListAsync());
        }

        var eventBus = new CapturingEventBus();
        await using (var restartedContext = await CreateContext(tenantId))
        {
            var publisher = CreatePublisher(restartedContext, eventBus);
            Assert.Equal(1, await publisher.PublishBatchAsync(CancellationToken.None));
        }

        await using var verify = await CreateContext(tenantId);
        var message = await verify.OutboxMessages.SingleAsync();
        Assert.Single(eventBus.Events);
        Assert.Equal(messageId, eventBus.Events[0].EventId);
        Assert.Single(await verify.StockBalances.ToListAsync());
        Assert.Single(await verify.StockMovements.ToListAsync());
        Assert.NotNull(message.PublishedAt);
        Assert.Equal(0, message.AttemptCount);
    }

    [Fact]
    public async Task FailedPublishingIsRetriedAndEventuallyMarkedPublished()
    {
        var tenantId = Guid.NewGuid();
        await ClearOutbox(tenantId);
        await AddOutboxMessage(
            tenantId,
            StockReservedIntegrationEvent.Create(
                tenantId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                2));
        using var metrics = new OutboxMetricsCollector();
        var eventBus = new CapturingEventBus(failuresRemaining: 1);

        await using (var firstAttemptContext = await CreateContext(tenantId))
        {
            Assert.Equal(1, await CreatePublisher(firstAttemptContext, eventBus)
                .PublishBatchAsync(CancellationToken.None));
        }

        await using (var afterFailure = await CreateContext(tenantId))
        {
            var message = await afterFailure.OutboxMessages.SingleAsync();
            Assert.Null(message.PublishedAt);
            Assert.Equal(1, message.AttemptCount);
            Assert.Null(message.DeadLetteredAt);
            Assert.NotNull(message.NextAttemptAt);
            Assert.Equal("Injected Kafka failure.", message.LastError);
        }

        await using (var makeRetryDue = await CreateContext(tenantId))
        {
            await makeRetryDue.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE outbox_messages SET next_attempt_at = {DateTimeOffset.UtcNow.AddSeconds(-1)}");
        }

        await using (var retryContext = await CreateContext(tenantId))
        {
            Assert.Equal(1, await CreatePublisher(retryContext, eventBus)
                .PublishBatchAsync(CancellationToken.None));
        }

        await using var verify = await CreateContext(tenantId);
        Assert.NotNull((await verify.OutboxMessages.SingleAsync()).PublishedAt);
        Assert.Equal(2, eventBus.PublishAttempts);
        Assert.Single(eventBus.Events);
        Assert.Equal(1, metrics.PublishedCount);
        Assert.Equal(1, metrics.FailedCount);
        Assert.Equal(1, metrics.RetryCount);
        Assert.Equal(0, metrics.QuarantinedCount);
        Assert.Equal(2, metrics.PublishDurations.Count);
    }

    [Fact]
    public async Task InvalidJsonOutboxPayloadIsQuarantined()
    {
        var tenantId = Guid.NewGuid();
        await ClearOutbox(tenantId);
        await AddOutboxMessage(
            tenantId,
            StockReservedIntegrationEvent.Create(
                tenantId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                1));
        await using (var setup = await CreateContext(tenantId))
        {
            await setup.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE outbox_messages SET payload = {"{invalid-json"}");
        }

        var eventBus = new CapturingEventBus();
        using var metrics = new OutboxMetricsCollector();
        await using (var publishContext = await CreateContext(tenantId))
        {
            Assert.Equal(1, await CreatePublisher(publishContext, eventBus)
                .PublishBatchAsync(CancellationToken.None));
        }

        await using var verify = await CreateContext(tenantId);
        var message = await verify.OutboxMessages.SingleAsync();
        Assert.Equal(1, message.AttemptCount);
        Assert.NotNull(message.DeadLetteredAt);
        Assert.Null(message.NextAttemptAt);
        Assert.Empty(eventBus.Events);
        Assert.Equal(0, metrics.FailedCount);
        Assert.Equal(0, metrics.RetryCount);
        Assert.Equal(1, metrics.QuarantinedCount);
    }

    [Fact]
    public async Task RepeatedPublishFailureQuarantinesMessageAtMaximumAttempts()
    {
        var tenantId = Guid.NewGuid();
        await ClearOutbox(tenantId);
        await AddOutboxMessage(
            tenantId,
            StockReservedIntegrationEvent.Create(
                tenantId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                2));
        await using (var setup = await CreateContext(tenantId))
        {
            await setup.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE outbox_messages SET attempt_count = {OutboxPublisher.MaximumAttempts - 1}");
        }

        var eventBus = new CapturingEventBus(failuresRemaining: 1);
        using var metrics = new OutboxMetricsCollector();
        await using (var publishContext = await CreateContext(tenantId))
        {
            Assert.Equal(1, await CreatePublisher(publishContext, eventBus)
                .PublishBatchAsync(CancellationToken.None));
        }

        await using (var verify = await CreateContext(tenantId))
        {
            var message = await verify.OutboxMessages.SingleAsync();
            Assert.Null(message.PublishedAt);
            Assert.Equal(OutboxPublisher.MaximumAttempts, message.AttemptCount);
            Assert.NotNull(message.DeadLetteredAt);
            Assert.Null(message.NextAttemptAt);
            Assert.Null(message.LeaseId);
            Assert.Equal("Injected Kafka failure.", message.LastError);
            Assert.Equal(0, (await new OutboxMessageRepository(verify)
                .GetMetricsSnapshotAsync(DateTimeOffset.UtcNow, CancellationToken.None)).PendingCount);
        }
        Assert.Equal(1, metrics.FailedCount);
        Assert.Equal(0, metrics.RetryCount);
        Assert.Equal(1, metrics.QuarantinedCount);

        await using var retryContext = await CreateContext(tenantId);
        Assert.Equal(0, await CreatePublisher(retryContext, eventBus)
            .PublishBatchAsync(CancellationToken.None));
        Assert.Equal(1, eventBus.PublishAttempts);
    }

    [Fact]
    public async Task UnsupportedOutboxEventIsQuarantinedWithoutPublishing()
    {
        var tenantId = Guid.NewGuid();
        await ClearOutbox(tenantId);
        await AddOutboxMessage(
            tenantId,
            StockReservedIntegrationEvent.Create(
                tenantId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                1));
        await using (var setup = await CreateContext(tenantId))
        {
            await setup.Database.ExecuteSqlRawAsync(
                "UPDATE outbox_messages SET event_type = 'Unknown.Inventory.Event'");
        }

        var eventBus = new CapturingEventBus();
        await using (var publishContext = await CreateContext(tenantId))
        {
            Assert.Equal(1, await CreatePublisher(publishContext, eventBus)
                .PublishBatchAsync(CancellationToken.None));
        }

        await using var verify = await CreateContext(tenantId);
        var message = await verify.OutboxMessages.SingleAsync();
        Assert.Equal(1, message.AttemptCount);
        Assert.NotNull(message.DeadLetteredAt);
        Assert.Contains("Unknown Inventory integration event type", message.LastError);
        Assert.Empty(eventBus.Events);
    }

    [Fact]
    public async Task ConcurrentPublishersClaimDifferentActiveLeases()
    {
        var tenantId = Guid.NewGuid();
        await ClearOutbox(tenantId);
        for (var index = 0; index < 12; index++)
        {
            await AddOutboxMessage(
                tenantId,
                StockReservedIntegrationEvent.Create(
                    tenantId,
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    1));
        }

        var claims = await Task.WhenAll(
            ClaimBatch(tenantId, Guid.NewGuid()),
            ClaimBatch(tenantId, Guid.NewGuid()));

        Assert.Equal(6, claims[0].Count);
        Assert.Equal(6, claims[1].Count);
        Assert.Empty(claims[0].Select(message => message.MessageId)
            .Intersect(claims[1].Select(message => message.MessageId)));
    }

    [Fact]
    public async Task ReclaimedLeaseFencesOldFailureWriter()
    {
        var tenantId = Guid.NewGuid();
        await ClearOutbox(tenantId);
        await AddOutboxMessage(
            tenantId,
            StockReservedIntegrationEvent.Create(
                tenantId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                1));
        var oldLeaseId = Guid.NewGuid();
        var newLeaseId = Guid.NewGuid();
        Guid messageId;

        await using (var oldOwner = await CreateContext(tenantId))
        {
            var claimed = await new OutboxMessageRepository(oldOwner).ClaimUnpublishedAsync(
                1,
                oldLeaseId,
                TimeSpan.FromMinutes(1),
                DateTimeOffset.UtcNow,
                CancellationToken.None);
            messageId = Assert.Single(claimed).MessageId;
        }

        await using (var expireLease = await CreateContext(tenantId))
        {
            await expireLease.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE outbox_messages SET lease_until = {DateTimeOffset.UtcNow.AddSeconds(-1)}");
        }

        await using (var newOwner = await CreateContext(tenantId))
        {
            var repository = new OutboxMessageRepository(newOwner);
            var reclaimed = await repository.ClaimUnpublishedAsync(
                1,
                newLeaseId,
                TimeSpan.FromMinutes(1),
                DateTimeOffset.UtcNow,
                CancellationToken.None);
            Assert.Equal(messageId, Assert.Single(reclaimed).MessageId);
            Assert.Equal(newLeaseId, (await newOwner.OutboxMessages.SingleAsync()).LeaseId);

            var oldFailureWasRejected = await repository.RecordFailureAsync(
                messageId,
                oldLeaseId,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow.AddSeconds(1),
                "stale publisher failure",
                quarantine: false,
                CancellationToken.None);
            Assert.False(oldFailureWasRejected);

            var currentFailureWasRecorded = await repository.RecordFailureAsync(
                messageId,
                newLeaseId,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow.AddSeconds(1),
                "current publisher failure",
                quarantine: false,
                CancellationToken.None);
            Assert.True(currentFailureWasRecorded);
        }

        await using var verify = await CreateContext(tenantId);
        var message = await verify.OutboxMessages.SingleAsync();
        Assert.Equal(1, message.AttemptCount);
        Assert.Equal("current publisher failure", message.LastError);
        Assert.Null(message.LeaseId);
    }

    [Fact]
    public async Task ExpiredLeaseCanStillBeUpdatedWhenNoNewOwnerHasClaimedIt()
    {
        var tenantId = Guid.NewGuid();
        await ClearOutbox(tenantId);
        await AddOutboxMessage(
            tenantId,
            StockReservedIntegrationEvent.Create(
                tenantId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                1));

        var leaseId = Guid.NewGuid();
        var claimedAt = new DateTimeOffset(2026, 11, 17, 12, 0, 0, TimeSpan.Zero);
        var leaseExpiresAt = claimedAt.AddMinutes(1);
        var failedAt = leaseExpiresAt.AddSeconds(1);
        var nextAttemptAt = failedAt.AddSeconds(2);
        Guid messageId;

        await using (var publisher = await CreateContext(tenantId))
        {
            var repository = new OutboxMessageRepository(publisher);
            var claimed = await repository.ClaimUnpublishedAsync(
                1,
                leaseId,
                TimeSpan.FromMinutes(1),
                claimedAt,
                CancellationToken.None);
            messageId = Assert.Single(claimed).MessageId;

            await publisher.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE outbox_messages SET lease_until = {leaseExpiresAt} WHERE message_id = {messageId}");

            var updated = await repository.RecordFailureAsync(
                messageId,
                leaseId,
                failedAt,
                nextAttemptAt,
                "failure after lease expiration",
                quarantine: false,
                CancellationToken.None);

            Assert.True(updated);
        }

        await using var verify = await CreateContext(tenantId);
        var message = await verify.OutboxMessages.SingleAsync(item => item.MessageId == messageId);
        Assert.Equal(1, message.AttemptCount);
        Assert.Equal("failure after lease expiration", message.LastError);
        Assert.Equal(nextAttemptAt, message.NextAttemptAt);
        Assert.Null(message.LeaseId);
        Assert.Null(message.LeaseUntil);
        Assert.Null(message.PublishedAt);
        Assert.Null(message.DeadLetteredAt);
    }

    [Fact]
    public async Task ReservationLifecycleWritesAndPublishesAllIntegrationEventContracts()
    {
        var tenantId = Guid.NewGuid();
        await ClearOutbox(tenantId);
        var warehouseId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        Guid releasedReservationId;
        Guid fulfilledReservationId;

        await using (var seed = await CreateContext(tenantId))
        {
            await seed.StockBalances.AddAsync(
                StockBalance.Create(tenantId, warehouseId, variantId, 10));
            await seed.SaveChangesAsync();
        }

        await using (var reserveContext = await CreateContext(tenantId))
        {
            var handler = new ReserveStockCommandHandler(
                new TestTenantContext(tenantId),
                new StockBalanceRepository(reserveContext),
                new StockReservationRepository(reserveContext),
                new OutboxMessageRepository(reserveContext),
                reserveContext);
            var released = await handler.Handle(
                new ReserveStockCommand(Guid.NewGuid(), warehouseId, variantId, 2),
                CancellationToken.None);
            var fulfilled = await handler.Handle(
                new ReserveStockCommand(Guid.NewGuid(), warehouseId, variantId, 3),
                CancellationToken.None);
            Assert.True(released.IsSuccess);
            Assert.True(fulfilled.IsSuccess);
            releasedReservationId = released.Value!.Id;
            fulfilledReservationId = fulfilled.Value!.Id;
        }

        await using (var releaseContext = await CreateContext(tenantId))
        {
            var handler = new ReleaseStockReservationCommandHandler(
                new TestTenantContext(tenantId),
                new StockBalanceRepository(releaseContext),
                new StockReservationRepository(releaseContext),
                new OutboxMessageRepository(releaseContext),
                releaseContext);
            Assert.True((await handler.Handle(
                new ReleaseStockReservationCommand(releasedReservationId),
                CancellationToken.None)).IsSuccess);
        }

        await using (var fulfillContext = await CreateContext(tenantId))
        {
            var handler = new FulfillStockReservationCommandHandler(
                new TestTenantContext(tenantId),
                new StockBalanceRepository(fulfillContext),
                new StockMovementRepository(fulfillContext),
                new StockReservationRepository(fulfillContext),
                new OutboxMessageRepository(fulfillContext),
                fulfillContext);
            Assert.True((await handler.Handle(
                new FulfillStockReservationCommand(fulfilledReservationId),
                CancellationToken.None)).IsSuccess);
        }

        var eventBus = new CapturingEventBus();
        var publishedCount = 0;
        while (true)
        {
            await using var publisherContext = await CreateContext(tenantId);
            var count = await CreatePublisher(publisherContext, eventBus)
                .PublishBatchAsync(CancellationToken.None);
            if (count == 0)
            {
                break;
            }

            publishedCount += count;
        }

        Assert.Equal(4, publishedCount);
        Assert.Equal(2, eventBus.Events.OfType<StockReservedIntegrationEvent>().Count());
        Assert.Single(eventBus.Events.OfType<StockReservationReleasedIntegrationEvent>());
        Assert.Single(eventBus.Events.OfType<StockReservationFulfilledIntegrationEvent>());
    }

    [Fact]
    public async Task CrashAfterKafkaAcceptsMessageCanCauseDuplicateWithStableEventId()
    {
        var tenantId = Guid.NewGuid();
        await ClearOutbox(tenantId);
        var integrationEvent = StockReservedIntegrationEvent.Create(
            tenantId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            1);
        await AddOutboxMessage(tenantId, integrationEvent);
        var eventBus = new CapturingEventBus();
        var leaseId = Guid.NewGuid();

        await using (var crashedPublisherContext = await CreateContext(tenantId))
        {
            var repository = new OutboxMessageRepository(crashedPublisherContext);
            var claimed = await repository.ClaimUnpublishedAsync(
                1,
                leaseId,
                TimeSpan.FromMilliseconds(20),
                DateTimeOffset.UtcNow,
                CancellationToken.None);
            var acceptedEvent = JsonSerializer.Deserialize<StockReservedIntegrationEvent>(claimed[0].Payload)!;

            await eventBus.PublishAsync(acceptedEvent, CancellationToken.None);
        }

        await using (var expireLease = await CreateContext(tenantId))
        {
            await expireLease.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE outbox_messages SET lease_until = {DateTimeOffset.UtcNow.AddSeconds(-1)}");
        }

        await using (var restartedContext = await CreateContext(tenantId))
        {
            Assert.Equal(1, await CreatePublisher(restartedContext, eventBus)
                .PublishBatchAsync(CancellationToken.None));
        }

        Assert.Equal(2, eventBus.Events.Count);
        Assert.All(eventBus.Events, item => Assert.Equal(integrationEvent.EventId, item.EventId));
    }

    [Fact]
    public async Task DatabaseAcknowledgementFailureIsNotRecordedAsKafkaFailureAndCanRedeliver()
    {
        var tenantId = Guid.NewGuid();
        await ClearOutbox(tenantId);
        var integrationEvent = StockReservedIntegrationEvent.Create(
            tenantId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            1);
        await AddOutboxMessage(tenantId, integrationEvent);
        using var metrics = new OutboxMetricsCollector();

        await using (var setup = await CreateContext(tenantId))
        {
            await setup.Database.ExecuteSqlRawAsync("""
                CREATE FUNCTION inventory_test_fail_outbox_ack() RETURNS trigger AS $$
                BEGIN
                    IF NEW.published_at IS DISTINCT FROM OLD.published_at
                       AND NEW.published_at IS NOT NULL THEN
                        RAISE EXCEPTION 'injected database acknowledgement failure';
                    END IF;
                    RETURN NEW;
                END;
                $$ LANGUAGE plpgsql;
                CREATE TRIGGER inventory_test_fail_outbox_ack_update
                BEFORE UPDATE ON outbox_messages
                FOR EACH ROW EXECUTE FUNCTION inventory_test_fail_outbox_ack();
                """);
            setup.ChangeTracker.Clear();
        }

        var eventBus = new CapturingEventBus();
        try
        {
            await using var publishContext = await CreateContext(tenantId);
            await Assert.ThrowsAsync<PostgresException>(() =>
                CreatePublisher(publishContext, eventBus).PublishBatchAsync(CancellationToken.None));
        }
        finally
        {
            await using var cleanup = await CreateContext(tenantId);
            await cleanup.Database.ExecuteSqlRawAsync("""
                DROP TRIGGER IF EXISTS inventory_test_fail_outbox_ack_update ON outbox_messages;
                DROP FUNCTION IF EXISTS inventory_test_fail_outbox_ack();
                """);
        }

        Assert.Single(eventBus.Events);
        Assert.Equal(integrationEvent.EventId, eventBus.Events[0].EventId);
        Assert.Equal(1, metrics.PublishedCount);
        Assert.Equal(0, metrics.FailedCount);
        Assert.Single(metrics.PublishDurations);

        await using (var expireLease = await CreateContext(tenantId))
        {
            var message = await expireLease.OutboxMessages.SingleAsync();
            Assert.Null(message.PublishedAt);
            Assert.Equal(0, message.AttemptCount);
            Assert.Null(message.NextAttemptAt);
            await expireLease.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE outbox_messages SET lease_until = {DateTimeOffset.UtcNow.AddSeconds(-1)}");
        }

        await using (var retryContext = await CreateContext(tenantId))
        {
            Assert.Equal(1, await CreatePublisher(retryContext, eventBus)
                .PublishBatchAsync(CancellationToken.None));
        }

        Assert.Equal(2, eventBus.Events.Count);
        Assert.All(eventBus.Events, item => Assert.Equal(integrationEvent.EventId, item.EventId));
        await using var verify = await CreateContext(tenantId);
        var stored = await verify.OutboxMessages.SingleAsync();
        Assert.NotNull(stored.PublishedAt);
        Assert.Equal(0, stored.AttemptCount);
    }

    [Fact]
    public async Task ExpiredLeaseCanBeReclaimedWhilePublisherIsProcessingAndFencesOldPublisher()
    {
        var tenantId = Guid.NewGuid();
        await ClearOutbox(tenantId);
        var integrationEvent = StockReservedIntegrationEvent.Create(
            tenantId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            1);
        await AddOutboxMessage(tenantId, integrationEvent);
        var blockingEventBus = new BlockingEventBus();
        await using var oldPublisherContext = await CreateContext(tenantId);
        var oldPublisherTask = CreatePublisher(oldPublisherContext, blockingEventBus)
            .PublishBatchAsync(CancellationToken.None);
        await blockingEventBus.PublishStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await using (var expireLease = await CreateContext(tenantId))
        {
            await expireLease.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE outbox_messages SET lease_until = {DateTimeOffset.UtcNow.AddSeconds(-1)}");
        }

        var retryBus = new CapturingEventBus();
        await using (var newPublisherContext = await CreateContext(tenantId))
        {
            Assert.Equal(1, await CreatePublisher(newPublisherContext, retryBus)
                .PublishBatchAsync(CancellationToken.None));
        }

        await using var afterNewPublisher = await CreateContext(tenantId);
        var publishedAt = (await afterNewPublisher.OutboxMessages.SingleAsync()).PublishedAt;
        Assert.NotNull(publishedAt);

        blockingEventBus.AllowPublishToReturn.TrySetResult();
        Assert.Equal(1, await oldPublisherTask.WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.Single(blockingEventBus.Events);
        Assert.Single(retryBus.Events);
        Assert.Equal(integrationEvent.EventId, blockingEventBus.Events[0].EventId);
        Assert.Equal(integrationEvent.EventId, retryBus.Events[0].EventId);
        await using var verify = await CreateContext(tenantId);
        var message = await verify.OutboxMessages.SingleAsync();
        Assert.Equal(publishedAt, message.PublishedAt);
        Assert.Null(message.LeaseId);
        Assert.Equal(0, message.AttemptCount);
        Assert.Empty(await verify.StockBalances.ToListAsync());
        Assert.Single(await verify.OutboxMessages.ToListAsync());
    }

    private async Task<IReadOnlyList<OutboxMessage>> ClaimBatch(Guid tenantId, Guid leaseId)
    {
        await using var dbContext = await CreateContext(tenantId);
        return await new OutboxMessageRepository(dbContext).ClaimUnpublishedAsync(
            6,
            leaseId,
            TimeSpan.FromMinutes(1),
            DateTimeOffset.UtcNow,
            CancellationToken.None);
    }

    private async Task AddOutboxMessage(Guid tenantId, IIntegrationEvent integrationEvent)
    {
        await using var dbContext = await CreateContext(tenantId);
        await new OutboxMessageRepository(dbContext).AddAsync(integrationEvent, CancellationToken.None);
        await dbContext.SaveChangesAsync();
    }

    private async Task ClearOutbox(Guid tenantId)
    {
        await using var dbContext = await CreateContext(tenantId);
        await dbContext.OutboxMessages.ExecuteDeleteAsync();
    }

    private async Task<InventoryDbContext> CreateContext(Guid tenantId)
    {
        var dbContext = fixture.CreateDbContext(tenantId, new TestTenantContext(tenantId));
        await dbContext.Database.MigrateAsync();
        return dbContext;
    }

    private static OutboxPublisher CreatePublisher(InventoryDbContext dbContext, IEventBus eventBus) =>
        new(new OutboxMessageRepository(dbContext), eventBus, NullLogger<OutboxPublisher>.Instance);

    private sealed class BlockingEventBus : IEventBus
    {
        public TaskCompletionSource PublishStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowPublishToReturn { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<IIntegrationEvent> Events { get; } = [];

        public async Task PublishAsync(
            IIntegrationEvent integrationEvent,
            CancellationToken cancellationToken = default)
        {
            Events.Add(integrationEvent);
            PublishStarted.TrySetResult();
            await AllowPublishToReturn.Task.WaitAsync(cancellationToken);
        }

        public Task PublishAsync(
            IEnumerable<IIntegrationEvent> events,
            CancellationToken cancellationToken = default) =>
            Task.WhenAll(events.Select(item => PublishAsync(item, cancellationToken)));
    }

    private sealed class OutboxMetricsCollector : IDisposable
    {
        private readonly MeterListener _listener = new();
        private long _publishedCount;
        private long _failedCount;
        private long _retryCount;
        private long _quarantinedCount;
        public ConcurrentBag<double> PublishDurations { get; } = [];

        public long PublishedCount => Interlocked.Read(ref _publishedCount);
        public long FailedCount => Interlocked.Read(ref _failedCount);
        public long RetryCount => Interlocked.Read(ref _retryCount);
        public long QuarantinedCount => Interlocked.Read(ref _quarantinedCount);

        public OutboxMetricsCollector()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == OutboxMetrics.MeterName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((instrument, measurement, _, _) =>
            {
                if (instrument.Name == "inventory.outbox.publish.success")
                {
                    Interlocked.Add(ref _publishedCount, measurement);
                }
                else if (instrument.Name == "inventory.outbox.publish.failure")
                {
                    Interlocked.Add(ref _failedCount, measurement);
                }
                else if (instrument.Name == "inventory.outbox.retry")
                {
                    Interlocked.Add(ref _retryCount, measurement);
                }
                else if (instrument.Name == "inventory.outbox.quarantined")
                {
                    Interlocked.Add(ref _quarantinedCount, measurement);
                }
            });
            _listener.SetMeasurementEventCallback<double>((instrument, measurement, _, _) =>
            {
                if (instrument.Name == "inventory.outbox.publish.duration")
                {
                    PublishDurations.Add(measurement);
                }
            });
            _listener.Start();
        }

        public void Dispose() => _listener.Dispose();
    }

    private sealed class CapturingEventBus(int failuresRemaining = 0) : IEventBus
    {
        public List<IIntegrationEvent> Events { get; } = [];
        public int PublishAttempts { get; private set; }
        private int _failuresRemaining = failuresRemaining;

        public Task PublishAsync(IIntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PublishAttempts++;
            if (_failuresRemaining > 0)
            {
                _failuresRemaining--;
                throw new InvalidOperationException("Injected Kafka failure.");
            }

            Events.Add(integrationEvent);
            return Task.CompletedTask;
        }

        public async Task PublishAsync(
            IEnumerable<IIntegrationEvent> events,
            CancellationToken cancellationToken = default)
        {
            foreach (var integrationEvent in events)
            {
                await PublishAsync(integrationEvent, cancellationToken);
            }
        }
    }

    private sealed class TestTenantContext(Guid tenantId) : IInventoryTenantContext
    {
        public Guid TenantId { get; } = tenantId;
    }
}
