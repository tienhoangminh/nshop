using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Globalization;
using AutoMapper;
using Confluent.Kafka;
using Elastic.Clients.Elasticsearch;
using Elastic.Transport;
using MediatR;
using MediatR.NotificationPublishers;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using MongoDB.Driver.Core.Clusters;
using MongoDB.Driver.Core.Connections;
using MongoDB.Driver.Core.Servers;
using nShop.Catalog.DomainEvents;
using nShop.Catalog.SyncService.Handlers;
using nShop.Catalog.SyncService.MongoDb;
using nShop.Catalog.SyncService.Abstractions;
using nShop.Infrastructure.KafkaPullService;
using nShop.Catalog.SyncService.Profiles;
using nShop.Core;
using nShop.Catalog.Client.Abstractions;
using StackExchange.Redis;

namespace nShop.Catalog.SyncService.Tests.KafkaPullService;

public class KafkaPullServiceWorkerTests
{
    [Fact]
    public async Task Successful_dispatch_commits_the_next_offset_after_all_handlers_complete()
    {
        var result = CreateResult(Offset: 4);
        var consumer = FakeConsumer.Create(result);
        var dispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mediator = FakeMediatorProxy.Create((_, _) =>
        {
            dispatched.TrySetResult();
            return Task.CompletedTask;
        });
        var producer = FakeProducer.Create();
        ConsumerConfig? capturedConfig = null;
        ProducerConfig? capturedProducerConfig = null;
        var worker = CreateWorker(
            mediator,
            consumer,
            config => capturedConfig = config,
            producer,
            captureProducerConfig: config => capturedProducerConfig = config);

        await worker.StartAsync(CancellationToken.None);
        var committed = await consumer.Committed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new Offset(5), committed.Offset);
        Assert.False(capturedConfig!.EnableAutoCommit);
        Assert.False(capturedConfig.EnableAutoOffsetStore);
        Assert.Equal(Acks.All, capturedProducerConfig!.Acks);
        Assert.True(capturedProducerConfig.EnableIdempotence);
        Assert.True(dispatched.Task.IsCompleted);

        await worker.StopAsync(CancellationToken.None);
        Assert.Equal(1, consumer.DeliveredMessages);
        Assert.Empty(producer.Proxy.Messages);
    }

    [Fact]
    public async Task Unresolved_failure_does_not_consume_a_later_message_before_dlq_confirmation()
    {
        var consumer = FakeConsumer.Create(CreateResult(Offset: 4), CreateResult(Offset: 5));
        var mediator = FakeMediatorProxy.Create((_, _) => Task.FromException(new InvalidOperationException("projection failed")));
        var deliveryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowDelivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var producer = FakeProducer.Create(async (_, _, cancellationToken) =>
        {
            deliveryStarted.TrySetResult();
            await allowDelivery.Task.WaitAsync(cancellationToken);
            return null!;
        });
        var worker = CreateWorker(mediator, consumer, producer: producer);

        await worker.StartAsync(CancellationToken.None);
        await deliveryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, consumer.DeliveredMessages);
        Assert.Empty(consumer.CommittedOffsets);
        allowDelivery.TrySetResult();
        var committed = await consumer.Committed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(new Offset(5), committed.Offset);
        Assert.Single(producer.Proxy.Messages);
    }

    [Fact]
    public async Task Cancellation_during_dispatch_does_not_commit_the_message()
    {
        var consumer = FakeConsumer.Create(CreateResult(Offset: 4));
        var dispatchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var mediator = FakeMediatorProxy.Create(async (_, cancellationToken) =>
        {
            dispatchStarted.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
        });
        var worker = CreateWorker(mediator, consumer);

        await worker.StartAsync(CancellationToken.None);
        await dispatchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Empty(consumer.CommittedOffsets);
        Assert.Equal(1, consumer.DeliveredMessages);
    }

    [Fact]
    public async Task Transient_failure_retries_and_commits_only_after_processing_succeeds()
    {
        var consumer = FakeConsumer.Create(CreateResult(Offset: 4));
        var attempts = 0;
        var producer = FakeProducer.Create();
        var worker = CreateWorker(
            FakeMediatorProxy.Create((_, _) => Interlocked.Increment(ref attempts) == 1
                ? Task.FromException(new InvalidOperationException("temporary"))
                : Task.CompletedTask),
            consumer,
            producer: producer,
            options: CreateOptions(maxAttempts: 3));

        await worker.StartAsync(CancellationToken.None);
        var committed = await consumer.Committed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(2, attempts);
        Assert.Equal(new Offset(5), committed.Offset);
        Assert.Empty(producer.Proxy.Messages);
    }

    [Fact]
    public async Task Retry_exhaustion_publishes_preserving_dlq_envelope_before_commit()
    {
        var original = CreateResult(Offset: 9);
        original.Message.Headers.Add("x-event-id", Encoding.UTF8.GetBytes(Guid.NewGuid().ToString()));
        original.Message.Headers.Add("trace", [0, 1, 255]);
        var consumer = FakeConsumer.Create(original);
        var attempts = 0;
        var deliveryStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowDelivery = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var producer = FakeProducer.Create(async (_, _, cancellationToken) =>
        {
            deliveryStarted.TrySetResult();
            await allowDelivery.Task.WaitAsync(cancellationToken);
            return null!;
        });
        var worker = CreateWorker(
            FakeMediatorProxy.Create((_, _) =>
            {
                Interlocked.Increment(ref attempts);
                return Task.FromException(new InvalidOperationException("projection failed"));
            }),
            consumer,
            producer: producer,
            options: CreateOptions(maxAttempts: 3));

        await worker.StartAsync(CancellationToken.None);
        await deliveryStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(consumer.CommittedOffsets);
        allowDelivery.TrySetResult();
        var committed = await consumer.Committed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(3, attempts);
        Assert.Equal(new Offset(10), committed.Offset);
        var published = Assert.Single(producer.Proxy.Messages);
        Assert.Equal("catalog-projection-dlq", published.Topic);
        Assert.Equal(original.Message.Key, published.Message.Key);
        using var envelope = JsonDocument.Parse(published.Message.Value);
        var root = envelope.RootElement;
        Assert.Equal("catalog-projection", root.GetProperty("topic").GetString());
        Assert.Equal(0, root.GetProperty("partition").GetInt32());
        Assert.Equal(9, root.GetProperty("offset").GetInt64());
        Assert.Equal(original.Message.Value, root.GetProperty("value").GetString());
        Assert.Equal("catalog-consumer-tests", root.GetProperty("consumerGroup").GetString());
        Assert.Equal(3, root.GetProperty("processingAttempts").GetInt32());
        Assert.Equal("Unclassified", root.GetProperty("failureCategory").GetString());
        var headers = root.GetProperty("headers").EnumerateArray().ToArray();
        Assert.Contains(headers, header => header.GetProperty("key").GetString() == "event-type");
        Assert.Contains(headers, header => header.GetProperty("key").GetString() == "x-event-id");
        Assert.Contains(headers, header => header.GetProperty("key").GetString() == "trace"
            && header.GetProperty("valueBase64").GetString() == Convert.ToBase64String([0, 1, 255]));
    }

    [Fact]
    public async Task Consumer_reconstructs_and_dispatches_complete_projection_metadata()
    {
        var result = CreateResult(
            Offset: 3,
            eventType: typeof(ProductCreatedEvent),
            value: JsonSerializer.Serialize(new ProductCreatedEvent()));
        result.Message.Headers.Remove("x-stream-revision");
        result.Message.Headers.Add("x-stream-revision", Encoding.UTF8.GetBytes(42UL.ToString(CultureInfo.InvariantCulture)));
        ProjectionEventMetadata? received = null;
        var consumer = FakeConsumer.Create(result);
        var worker = CreateWorker(
            FakeMediatorProxy.Create((notification, _) =>
            {
                received = ((EventNotification)notification).Metadata;
                return Task.CompletedTask;
            }),
            consumer);

        await worker.StartAsync(CancellationToken.None);
        await consumer.Committed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.NotNull(received);
        Assert.Equal(Guid.Parse("11111111-1111-1111-1111-111111111111"), received.EventId);
        Assert.Equal("test-key", received.StreamId);
        Assert.Equal(42UL, received.StreamRevision);
    }

    [Fact]
    public async Task Read_model_notification_passes_exact_event_and_metadata_to_mongo_handler()
    {
        var catalogEvent = new ProductCreatedEvent
        {
            ProductId = Guid.NewGuid(),
            Name = "Metadata test"
        };
        var metadata = new ProjectionEventMetadata(
            Guid.Parse("22222222-2222-2222-2222-222222222222"),
            "aggregate-stream",
            0UL);
        var handler = new CapturingReadModelSyncEventHandler();
        var factory = new CapturingReadModelSyncFactory(handler);
        var notificationHandler = new ReadModelSyncNotificationHandler(
            factory,
            NullLogger<ReadModelSyncNotificationHandler>.Instance);

        await notificationHandler.Handle(
            new EventNotification(catalogEvent, metadata),
            CancellationToken.None);

        Assert.Same(catalogEvent, handler.CatalogEvent);
        Assert.Equal(metadata, handler.Metadata);
        Assert.Equal(0UL, handler.Metadata!.StreamRevision);
        Assert.Equal(1, factory.GetSyncEventHandlerCalls);
    }

    [Fact]
    public async Task Read_model_notification_rejects_missing_metadata_before_mongo_dispatch()
    {
        var factory = new CapturingReadModelSyncFactory(
            new CapturingReadModelSyncEventHandler());
        var notificationHandler = new ReadModelSyncNotificationHandler(
            factory,
            NullLogger<ReadModelSyncNotificationHandler>.Instance);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            notificationHandler.Handle(
                new EventNotification(new ProductCreatedEvent()),
                CancellationToken.None));

        Assert.Equal(0, factory.GetSyncEventHandlerCalls);
    }

    [Theory]
    [InlineData("x-event-id", "")]
    [InlineData("x-stream-id", "")]
    [InlineData("x-stream-revision", "not-a-ulong")]
    [InlineData("x-stream-id", "different-stream")]
    public async Task Malformed_projection_metadata_goes_directly_to_dlq(
        string headerName,
        string headerValue)
    {
        var result = CreateResult(
            Offset: 7,
            eventType: typeof(ProductCreatedEvent),
            value: JsonSerializer.Serialize(new ProductCreatedEvent()));
        result.Message.Headers.Remove(headerName);
        if (!string.IsNullOrEmpty(headerValue))
        {
            result.Message.Headers.Add(headerName, Encoding.UTF8.GetBytes(headerValue));
        }
        var consumer = FakeConsumer.Create(result);
        var producer = FakeProducer.Create();
        var worker = CreateWorker(
            FakeMediatorProxy.Create((_, _) => Task.CompletedTask),
            consumer,
            producer: producer,
            options: CreateOptions(maxAttempts: 4));

        await worker.StartAsync(CancellationToken.None);
        var committed = await consumer.Committed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);
        Assert.Equal(new Offset(8), committed.Offset);
        Assert.Single(producer.Proxy.Messages);
    }

    [Theory]
    [InlineData("unknown", """{"Value":"payload"}""")]
    [InlineData("System.String", "\"not-a-catalog-event\"")]
    [InlineData(null, "{")]
    public async Task Unsupported_type_or_malformed_payload_goes_directly_to_dlq(string? typeName, string payload)
    {
        var result = CreateResult(Offset: 2, value: payload);
        if (typeName != null)
        {
            result.Message.Headers = new Headers { { "event-type", Encoding.UTF8.GetBytes(typeName) } };
        }

        var consumer = FakeConsumer.Create(result);
        var producer = FakeProducer.Create();
        var worker = CreateWorker(
            FakeMediatorProxy.Create((_, _) => Task.CompletedTask),
            consumer,
            producer: producer,
            options: CreateOptions(maxAttempts: 4));

        await worker.StartAsync(CancellationToken.None);
        var committed = await consumer.Committed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(new Offset(3), committed.Offset);
        var published = Assert.Single(producer.Proxy.Messages);
        using var envelope = JsonDocument.Parse(published.Message.Value);
        Assert.Equal("Permanent", envelope.RootElement.GetProperty("failureCategory").GetString());
        Assert.Equal(1, envelope.RootElement.GetProperty("processingAttempts").GetInt32());
        Assert.Equal(1, consumer.DeliveredMessages);
    }

    [Fact]
    public void Catalog_failure_classifier_distinguishes_permanent_transient_and_unclassified_errors()
    {
        Assert.Equal(KafkaFailureCategory.Permanent,
            CatalogProjectionFailureClassifier.Classify(new JsonException("invalid payload")));
        Assert.Equal(KafkaFailureCategory.Retryable,
            CatalogProjectionFailureClassifier.Classify(new MongoConnectionException(
                new ConnectionId(new ServerId(new ClusterId(), new DnsEndPoint("localhost", 27017))),
                "temporary")));
        Assert.Equal(KafkaFailureCategory.Retryable,
            CatalogProjectionFailureClassifier.Classify(new RedisConnectionException(
                ConnectionFailureType.SocketFailure,
                "temporary")));
        Assert.Equal(KafkaFailureCategory.Retryable,
            CatalogProjectionFailureClassifier.Classify(new TransportException("temporary")));
        Assert.Equal(KafkaFailureCategory.Unclassified,
            CatalogProjectionFailureClassifier.Classify(new InvalidOperationException("unknown projection failure")));
    }

    [Fact]
    public async Task Cancellation_during_retry_backoff_does_not_retry_publish_or_commit()
    {
        var consumer = FakeConsumer.Create(CreateResult(Offset: 4));
        var processingStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        var producer = FakeProducer.Create();
        var worker = CreateWorker(
            FakeMediatorProxy.Create((_, _) =>
            {
                Interlocked.Increment(ref attempts);
                processingStarted.TrySetResult();
                return Task.FromException(new InvalidOperationException("temporary"));
            }),
            consumer,
            producer: producer,
            options: CreateOptions(maxAttempts: 3, initialBackoffMilliseconds: 30000));

        await worker.StartAsync(CancellationToken.None);
        await processingStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(1, attempts);
        Assert.Empty(consumer.CommittedOffsets);
        Assert.Empty(producer.Proxy.Messages);
    }

    [Fact]
    public async Task Cancellation_during_dlq_publish_does_not_commit_unfinished_message()
    {
        var consumer = FakeConsumer.Create(CreateResult(Offset: 4));
        var publishing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var producer = FakeProducer.Create(async (_, _, cancellationToken) =>
        {
            publishing.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return null!;
        });
        var worker = CreateWorker(
            FakeMediatorProxy.Create((_, _) => Task.FromException(new InvalidOperationException("projection failed"))),
            consumer,
            producer: producer);

        await worker.StartAsync(CancellationToken.None);
        await publishing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Empty(consumer.CommittedOffsets);
        Assert.Single(producer.Proxy.Messages);
    }

    [Fact]
    public async Task Dlq_failure_leaves_source_offset_uncommitted_and_reconnects()
    {
        var consumer = FakeConsumer.Create(CreateResult(Offset: 4));
        var producer = FakeProducer.Create((_, _, _) =>
            Task.FromException<DeliveryResult<string, string>>(new KafkaException(new Error(ErrorCode.Local_MsgTimedOut))));
        var worker = CreateWorker(
            FakeMediatorProxy.Create((_, _) => Task.FromException(new InvalidOperationException("permanent projection failure"))),
            consumer,
            producer: producer);

        await worker.StartAsync(CancellationToken.None);
        await producer.Proxy.Published.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Empty(consumer.CommittedOffsets);
        Assert.Single(producer.Proxy.Messages);
        Assert.Equal(1, consumer.ConsumeCalls);
    }

    [Fact]
    public async Task Dlq_success_followed_by_commit_failure_is_not_reported_as_success()
    {
        var consumer = FakeConsumer.Create(CreateResult(Offset: 4));
        consumer.Proxy.CommitException = new InvalidOperationException("commit failed");
        var producer = FakeProducer.Create();
        var worker = CreateWorker(
            FakeMediatorProxy.Create((_, _) => Task.FromException(new InvalidOperationException("projection failed"))),
            consumer,
            producer: producer);

        await worker.StartAsync(CancellationToken.None);
        await producer.Proxy.Published.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await consumer.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Single(producer.Proxy.Messages);
        Assert.Empty(consumer.CommittedOffsets);
        Assert.Equal(1, consumer.CommitCalls);
        Assert.Equal(1, consumer.ConsumeCalls);
    }

    [Fact]
    public async Task Commit_failure_stops_the_consumer_without_processing_another_message()
    {
        var consumer = FakeConsumer.Create(CreateResult(Offset: 4), CreateResult(Offset: 5));
        consumer.Proxy.CommitException = new InvalidOperationException("commit failed");
        var producer = FakeProducer.Create();
        var mediator = FakeMediatorProxy.Create((_, _) => Task.CompletedTask);
        var worker = CreateWorker(mediator, consumer, producer: producer);

        await worker.StartAsync(CancellationToken.None);
        await consumer.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(1, consumer.CommitCalls);
        Assert.Equal(1, consumer.ConsumeCalls);
        Assert.Empty(consumer.CommittedOffsets);
        Assert.Empty(producer.Proxy.Messages);
    }

    [Fact]
    public async Task Processing_failure_closes_consumer_and_reconnects_same_group_before_redelivery()
    {
        var failedMessage = CreateResult(Offset: 4);
        var firstConsumer = FakeConsumer.Create(failedMessage);
        var replacementConsumer = FakeConsumer.Create(failedMessage);
        var factoryCalls = 0;
        var mediatorCalls = 0;
        var mediator = FakeMediatorProxy.Create((_, _) =>
        {
            if (Interlocked.Increment(ref mediatorCalls) == 1)
            {
                return Task.FromException(new InvalidOperationException("temporary projection failure"));
            }

            return Task.CompletedTask;
        });
        var options = CreateOptions();
        var producerCalls = 0;
        var producer = FakeProducer.Create((_, _, _) =>
        {
            if (producerCalls++ == 0)
            {
                return Task.FromException<DeliveryResult<string, string>>(
                    new KafkaException(new Error(ErrorCode.Local_MsgTimedOut)));
            }

            return Task.FromResult<DeliveryResult<string, string>>(null!);
        });
        var worker = new KafkaPullServiceWorker(
            options,
            mediator,
            NullLoggerFactory.Instance,
            _ =>
            {
                if (Interlocked.Increment(ref factoryCalls) == 1)
                {
                    return firstConsumer.Instance;
                }

                Assert.True(firstConsumer.Proxy.Closed.Task.IsCompleted);
                Assert.True(firstConsumer.Proxy.Disposed);
                return replacementConsumer.Instance;
            },
            _ => producer.Instance);
        using var shutdown = new CancellationTokenSource();

        await worker.StartAsync(shutdown.Token);
        var committed = await replacementConsumer.Committed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        shutdown.Cancel();
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(2, factoryCalls);
        Assert.Equal(2, mediatorCalls);
        Assert.Equal(1, producerCalls);
        Assert.Equal(1, firstConsumer.DeliveredMessages);
        Assert.Equal(1, replacementConsumer.DeliveredMessages);
        Assert.Equal(new Offset(5), committed.Offset);
        Assert.True(firstConsumer.Proxy.Closed.Task.IsCompleted);
        Assert.True(firstConsumer.Proxy.Disposed);
        Assert.True(replacementConsumer.Proxy.Subscribed.Task.IsCompleted);
    }

    [Fact]
    public async Task Concurrent_notification_handler_failure_routes_whole_message_to_dlq()
    {
        var state = new HandlerState();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMediatR(config =>
        {
            config.RegisterServicesFromAssembly(typeof(SuccessfulTestProjectionHandler).Assembly);
            config.NotificationPublisher = new TaskWhenAllPublisher();
        });
        services.AddSingleton(state);
        await using var provider = services.BuildServiceProvider();
        var mediator = provider.GetRequiredService<IMediator>();
        var consumer = FakeConsumer.Create(CreateResult(Offset: 4));
        var producer = FakeProducer.Create();
        var worker = CreateWorker(mediator, consumer, producer: producer);

        await worker.StartAsync(CancellationToken.None);
        await consumer.Committed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.True(state.SuccessfulHandlerCompleted);
        Assert.Single(consumer.CommittedOffsets);
        Assert.Equal(1, consumer.DeliveredMessages);
        Assert.Single(producer.Proxy.Messages);
    }

    [Fact]
    public async Task All_concurrent_notification_handlers_succeed_before_offset_commit()
    {
        var state = new HandlerState { FailNotification = false };
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMediatR(config =>
        {
            config.RegisterServicesFromAssembly(typeof(SuccessfulTestProjectionHandler).Assembly);
            config.NotificationPublisher = new TaskWhenAllPublisher();
        });
        services.AddSingleton(state);
        await using var provider = services.BuildServiceProvider();
        var mediator = provider.GetRequiredService<IMediator>();
        var consumer = FakeConsumer.Create(CreateResult(Offset: 4));
        var worker = CreateWorker(mediator, consumer);

        await worker.StartAsync(CancellationToken.None);
        var committed = await consumer.Committed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.True(state.SuccessfulHandlerCompleted);
        Assert.Equal(new Offset(5), committed.Offset);
        Assert.Single(consumer.CommittedOffsets);
    }

    [Fact]
    public async Task Mongo_failure_propagates_from_the_read_model_handler()
    {
        var mongoClient = MongoClientProxy.CreateFailingClient();
        var handler = new MongoDbReadModelSyncFactory(mongoClient, NullLoggerFactory.Instance)
            .GetSyncEventHandler();
        var evt = new ProductCreatedEvent { ProductId = Guid.NewGuid() };
        var consumer = FakeConsumer.Create(CreateResult(
            Offset: 4,
            eventType: typeof(ProductCreatedEvent),
            value: JsonSerializer.Serialize(evt)));
        var mediator = FakeMediatorProxy.Create((notification, cancellationToken) =>
            handler.HandleAsync(
                (ICatalogEvent)((EventNotification)notification).Event,
                new ProjectionEventMetadata(
                    Guid.Parse("11111111-1111-1111-1111-111111111111"),
                    "test-key",
                    0UL),
                cancellationToken));
        var producer = FakeProducer.Create();
        var worker = CreateWorker(mediator, consumer, producer: producer);

        await worker.StartAsync(CancellationToken.None);
        await consumer.Committed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Single(consumer.CommittedOffsets);
        Assert.Equal(1, consumer.DeliveredMessages);
        Assert.Single(producer.Proxy.Messages);
    }

    [Fact]
    public async Task Elasticsearch_failure_propagates_from_the_index_handler()
    {
        var mapper = new MapperConfiguration(config => config.AddProfile<DomainEvent2ElasticProfile>())
            .CreateMapper();
        var clientSettings = new ElasticsearchClientSettings(new Uri("http://127.0.0.1:1"))
            .RequestTimeout(TimeSpan.FromMilliseconds(250));
        var handler = new ElasticsearchSyncNotificationHandler(
            mapper,
            new ElasticsearchClient(clientSettings),
            NullLogger<ElasticsearchSyncNotificationHandler>.Instance);
        var evt = new ProductCreatedEvent { ProductId = Guid.NewGuid() };
        var consumer = FakeConsumer.Create(CreateResult(
            Offset: 4,
            eventType: typeof(ProductCreatedEvent),
            value: JsonSerializer.Serialize(evt)));
        var mediator = FakeMediatorProxy.Create((notification, cancellationToken) =>
            handler.Handle((EventNotification)notification, cancellationToken));
        var producer = FakeProducer.Create();
        var worker = CreateWorker(mediator, consumer, producer: producer);

        await worker.StartAsync(CancellationToken.None);
        await consumer.Committed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Single(consumer.CommittedOffsets);
        Assert.Equal(1, consumer.DeliveredMessages);
        Assert.Single(producer.Proxy.Messages);
    }

    [Fact]
    public async Task Cache_failure_propagates_from_the_cache_handler()
    {
        var cache = DispatchProxy.Create<IDistributedCache, ThrowingCacheProxy>();
        var evt = new ProductDeletedEvent { ProductId = Guid.NewGuid() };
        var handler = new CacheSyncNotificationHandler(
            new MapperConfiguration(_ => { }).CreateMapper(),
            cache,
            NullLogger<CacheSyncNotificationHandler>.Instance);
        var consumer = FakeConsumer.Create(CreateResult(
            Offset: 4,
            eventType: typeof(ProductDeletedEvent),
            value: JsonSerializer.Serialize(evt)));
        var mediator = FakeMediatorProxy.Create((notification, cancellationToken) =>
            handler.Handle((EventNotification)notification, cancellationToken));
        var producer = FakeProducer.Create();
        var worker = CreateWorker(mediator, consumer, producer: producer);

        await worker.StartAsync(CancellationToken.None);
        await consumer.Committed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Single(consumer.CommittedOffsets);
        Assert.Equal(1, consumer.DeliveredMessages);
        Assert.Single(producer.Proxy.Messages);
    }

    private static KafkaPullServiceWorker CreateWorker(
        IMediator mediator,
        FakeConsumer consumer,
        Action<ConsumerConfig>? captureConfig = null,
        FakeProducer? producer = null,
        IOptions<KafkaPullServiceWorkerOptions>? options = null,
        Action<ProducerConfig>? captureProducerConfig = null)
    {
        return new KafkaPullServiceWorker(
            options ?? CreateOptions(),
            mediator,
            NullLoggerFactory.Instance,
            config =>
            {
                captureConfig?.Invoke(config);
                return consumer.Instance;
            },
            config =>
            {
                captureProducerConfig?.Invoke(config);
                return (producer ?? FakeProducer.Create()).Instance;
            });
    }

    private static IOptions<KafkaPullServiceWorkerOptions> CreateOptions(
        int maxAttempts = 1,
        int initialBackoffMilliseconds = 0) =>
        Options.Create(new KafkaPullServiceWorkerOptions
        {
            ServiceName = "Catalog.Consumer.Tests",
            BootstrapServers = "unused:9092",
            GroupId = "catalog-consumer-tests",
            Topic = "catalog-projection",
            DlqTopic = "catalog-projection-dlq",
            MaxProcessingAttempts = maxAttempts,
            RetryInitialBackoffMilliseconds = initialBackoffMilliseconds,
            RetryMaxBackoffMilliseconds = 30000,
            ClassifyException = CatalogProjectionFailureClassifier.Classify,
            IsSupportedEventType = type =>
                typeof(ICatalogEvent).IsAssignableFrom(type)
                || typeof(nShop.Core.IntegrationEvent.IIntegrationEvent).IsAssignableFrom(type),
            LoadEventType = type => type switch
            {
                var name when name == typeof(TestPayload).FullName => typeof(TestPayload),
                var name when name == typeof(ProductCreatedEvent).FullName => typeof(ProductCreatedEvent),
                var name when name == typeof(ProductDeletedEvent).FullName => typeof(ProductDeletedEvent),
                _ => null
            }
        });

    private static ConsumeResult<string, string> CreateResult(
        long Offset,
        Type? eventType = null,
        string? value = null)
    {
        eventType ??= typeof(TestPayload);
        var message = new Message<string, string>
        {
            Key = "test-key",
            Value = value ?? """{"Value":"payload"}""",
            Headers = new Headers
            {
                { "event-type", Encoding.UTF8.GetBytes(eventType.FullName!) },
                { "x-event-id", Encoding.UTF8.GetBytes(Guid.Parse("11111111-1111-1111-1111-111111111111").ToString()) },
                { "x-stream-id", Encoding.UTF8.GetBytes("test-key") },
                { "x-stream-revision", Encoding.UTF8.GetBytes(0UL.ToString(CultureInfo.InvariantCulture)) }
            }
        };

        return new ConsumeResult<string, string>
        {
            Topic = "catalog-projection",
            Partition = new Partition(0),
            Offset = new Offset(Offset),
            Message = message
        };
    }

    public sealed class TestPayload : ProductCreatedEvent
    {
        public string Value { get; set; } = string.Empty;
    }

    private sealed class FakeConsumer
    {
        public required IConsumer<string, string> Instance { get; init; }
        public required FakeConsumerProxy Proxy { get; init; }

        public TaskCompletionSource<TopicPartitionOffset> Committed => Proxy.Committed;
        public TaskCompletionSource Closed => Proxy.Closed;
        public List<TopicPartitionOffset> CommittedOffsets => Proxy.CommittedOffsets;
        public int ConsumeCalls => Proxy.ConsumeCalls;
        public int DeliveredMessages => Proxy.DeliveredMessages;
        public int CommitCalls => Proxy.CommitCalls;

        public static FakeConsumer Create(params ConsumeResult<string, string>[] results)
        {
            var instance = DispatchProxy.Create<IConsumer<string, string>, FakeConsumerProxy>();
            var proxy = (FakeConsumerProxy)(object)instance;
            proxy.Results = new Queue<ConsumeResult<string, string>>(results);
            return new FakeConsumer { Instance = instance, Proxy = proxy };
        }
    }

    private sealed class FakeProducer
    {
        public required IProducer<string, string> Instance { get; init; }
        public required FakeProducerProxy Proxy { get; init; }

        public static FakeProducer Create(
            Func<string, Message<string, string>, CancellationToken, Task<DeliveryResult<string, string>>>? publish = null)
        {
            var instance = DispatchProxy.Create<IProducer<string, string>, FakeProducerProxy>();
            var proxy = (FakeProducerProxy)(object)instance;
            proxy.Publish = publish ?? ((_, _, _) =>
                Task.FromResult<DeliveryResult<string, string>>(null!));
            return new FakeProducer { Instance = instance, Proxy = proxy };
        }
    }

    public class FakeProducerProxy : DispatchProxy
    {
        public Func<string, Message<string, string>, CancellationToken, Task<DeliveryResult<string, string>>> Publish { get; set; } =
            (_, _, _) => Task.FromResult<DeliveryResult<string, string>>(null!);
        public List<(string Topic, Message<string, string> Message)> Messages { get; } = [];
        public TaskCompletionSource Published { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "ProduceAsync")
            {
                var topic = (string)args![0]!;
                var message = (Message<string, string>)args[1]!;
                var cancellationToken = args.OfType<CancellationToken>().FirstOrDefault();
                Messages.Add((topic, message));
                Published.TrySetResult();
                return Publish(topic, message, cancellationToken);
            }

            if (targetMethod?.Name is "Dispose" or "Flush")
            {
                return targetMethod.ReturnType == typeof(int) ? 0 : null;
            }

            throw new NotSupportedException($"Unexpected producer call: {targetMethod?.Name}");
        }
    }

    public class FakeConsumerProxy : DispatchProxy
    {
        public Queue<ConsumeResult<string, string>> Results { get; set; } = new();
        public TaskCompletionSource<TopicPartitionOffset> Committed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Closed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Subscribed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<TopicPartitionOffset> CommittedOffsets { get; } = [];
        public Exception? CommitException { get; set; }
        public bool Disposed { get; private set; }
        public int ConsumeCalls { get; private set; }
        public int DeliveredMessages { get; private set; }
        public int CommitCalls { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case "Subscribe":
                    Subscribed.TrySetResult();
                    return null;
                case "Consume":
                    ConsumeCalls++;
                    if (Results.TryDequeue(out var result))
                    {
                        DeliveredMessages++;
                        return result;
                    }

                    var cancellationToken = (CancellationToken)args![0]!;
                    cancellationToken.WaitHandle.WaitOne();
                    throw new OperationCanceledException(cancellationToken);
                case "Commit":
                    CommitCalls++;
                    if (CommitException != null)
                    {
                        throw CommitException;
                    }

                    var offsets = ((IEnumerable<TopicPartitionOffset>)args![0]!).ToList();
                    CommittedOffsets.AddRange(offsets);
                    Committed.TrySetResult(offsets.Single());
                    return offsets;
                case "Close":
                    Closed.TrySetResult();
                    return null;
                case "Dispose":
                    Disposed = true;
                    return null;
                default:
                    throw new NotSupportedException($"Unexpected consumer call: {targetMethod?.Name}");
            }
        }
    }

    public class FakeMediatorProxy : DispatchProxy
    {
        public Func<INotification, CancellationToken, Task> Dispatch { get; set; } =
            (_, _) => Task.CompletedTask;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "Publish" && targetMethod.ReturnType == typeof(Task))
            {
                var notification = args?.OfType<INotification>().Single()
                    ?? throw new InvalidOperationException("Expected an INotification.");
                var cancellationToken = args.OfType<CancellationToken>().FirstOrDefault();
                return Dispatch(notification, cancellationToken);
            }

            throw new NotSupportedException($"Unexpected mediator call: {targetMethod?.Name}");
        }

        public static IMediator Create(Func<INotification, CancellationToken, Task> dispatch)
        {
            var mediator = DispatchProxy.Create<IMediator, FakeMediatorProxy>();
            ((FakeMediatorProxy)(object)mediator).Dispatch = dispatch;
            return mediator;
        }
    }

    public class ThrowingCacheProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name switch
            {
                "SetAsync" or "RemoveAsync" => Task.FromException(new InvalidOperationException("cache unavailable")),
                _ => throw new NotSupportedException($"Unexpected cache call: {targetMethod?.Name}")
            };
    }

    public sealed class HandlerState
    {
        public bool SuccessfulHandlerCompleted { get; set; }
        public bool FailNotification { get; set; } = true;
    }

    public sealed class SuccessfulTestProjectionHandler(HandlerState state)
        : INotificationHandler<EventNotification>
    {
        public Task Handle(EventNotification notification, CancellationToken cancellationToken)
        {
            state.SuccessfulHandlerCompleted = true;
            return Task.CompletedTask;
        }
    }

    public sealed class FailingTestProjectionHandler : INotificationHandler<EventNotification>
    {
        private readonly HandlerState state;

        public FailingTestProjectionHandler(HandlerState state) => this.state = state;

        public Task Handle(EventNotification notification, CancellationToken cancellationToken) =>
            state.FailNotification
                ? Task.FromException(new InvalidOperationException("projection handler failed"))
                : Task.CompletedTask;
    }

    private sealed class CapturingReadModelSyncEventHandler : IReadModelSyncEventHandler
    {
        public ICatalogEvent? CatalogEvent { get; private set; }
        public ProjectionEventMetadata? Metadata { get; private set; }

        public Task HandleAsync(
            ICatalogEvent catalogEvent,
            ProjectionEventMetadata metadata,
            CancellationToken cancellationToken = default)
        {
            CatalogEvent = catalogEvent;
            Metadata = metadata;
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingReadModelSyncFactory(
        IReadModelSyncEventHandler eventHandler) : IReadModelSyncFactory
    {
        public int GetSyncEventHandlerCalls { get; private set; }

        public IReadModelSyncEventHandler GetSyncEventHandler()
        {
            GetSyncEventHandlerCalls++;
            return eventHandler;
        }

        public IReadModelSyncDataReader<T> GetReader<T>() where T : class, IDto =>
            throw new NotSupportedException();
    }

    public class MongoClientProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "GetDatabase")
            {
                return DatabaseProxy.Create();
            }

            throw new NotSupportedException($"Unexpected Mongo client call: {targetMethod?.Name}");
        }

        public static IMongoClient CreateFailingClient() =>
            DispatchProxy.Create<IMongoClient, MongoClientProxy>();
    }

    public class DatabaseProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "GetCollection")
            {
                var collectionType = typeof(CollectionProxy<>).MakeGenericType(targetMethod.GetGenericArguments()[0]);
                return DispatchProxy.Create(
                    targetMethod.ReturnType,
                    collectionType);
            }

            throw new NotSupportedException($"Unexpected Mongo database call: {targetMethod?.Name}");
        }

        public static IMongoDatabase Create() =>
            DispatchProxy.Create<IMongoDatabase, DatabaseProxy>();
    }

    public class CollectionProxy<TDocument> : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new MongoException($"Mongo operation {targetMethod?.Name} failed.");
    }
}
