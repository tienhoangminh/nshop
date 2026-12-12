using System.Reflection;
using System.Text;
using System.Text.Json;
using AutoMapper;
using Confluent.Kafka;
using Elastic.Clients.Elasticsearch;
using MediatR;
using MediatR.NotificationPublishers;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Driver;
using nShop.Catalog.DomainEvents;
using nShop.Catalog.SyncService.Handlers;
using nShop.Catalog.SyncService.MongoDb;
using nShop.Infrastructure.KafkaPullService;
using nShop.Catalog.SyncService.Profiles;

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
        ConsumerConfig? capturedConfig = null;
        var worker = CreateWorker(mediator, consumer, config => capturedConfig = config);

        await worker.StartAsync(CancellationToken.None);
        var committed = await consumer.Committed.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(new Offset(5), committed.Offset);
        Assert.False(capturedConfig!.EnableAutoCommit);
        Assert.False(capturedConfig.EnableAutoOffsetStore);
        Assert.True(dispatched.Task.IsCompleted);

        await worker.StopAsync(CancellationToken.None);
        Assert.Equal(1, consumer.DeliveredMessages);
    }

    [Fact]
    public async Task Dispatch_failure_does_not_commit_or_consume_a_later_message()
    {
        var consumer = FakeConsumer.Create(CreateResult(Offset: 4), CreateResult(Offset: 5));
        var mediator = FakeMediatorProxy.Create((_, _) => Task.FromException(new InvalidOperationException("projection failed")));
        var worker = CreateWorker(mediator, consumer);

        await worker.StartAsync(CancellationToken.None);
        await consumer.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Empty(consumer.CommittedOffsets);
        Assert.Equal(1, consumer.ConsumeCalls);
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
        Assert.Equal(1, consumer.ConsumeCalls);
    }

    [Fact]
    public async Task Commit_failure_stops_the_consumer_without_processing_another_message()
    {
        var consumer = FakeConsumer.Create(CreateResult(Offset: 4), CreateResult(Offset: 5));
        consumer.Proxy.CommitException = new InvalidOperationException("commit failed");
        var mediator = FakeMediatorProxy.Create((_, _) => Task.CompletedTask);
        var worker = CreateWorker(mediator, consumer);

        await worker.StartAsync(CancellationToken.None);
        await consumer.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(1, consumer.CommitCalls);
        Assert.Equal(1, consumer.ConsumeCalls);
        Assert.Empty(consumer.CommittedOffsets);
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
            });
        using var shutdown = new CancellationTokenSource();

        await worker.StartAsync(shutdown.Token);
        var committed = await replacementConsumer.Committed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        shutdown.Cancel();
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(2, factoryCalls);
        Assert.Equal(2, mediatorCalls);
        Assert.Equal(1, firstConsumer.DeliveredMessages);
        Assert.Equal(1, replacementConsumer.DeliveredMessages);
        Assert.Equal(new Offset(5), committed.Offset);
        Assert.True(firstConsumer.Proxy.Closed.Task.IsCompleted);
        Assert.True(firstConsumer.Proxy.Disposed);
        Assert.True(replacementConsumer.Proxy.Subscribed.Task.IsCompleted);
    }

    [Fact]
    public async Task Concurrent_notification_handlers_propagate_failure_and_prevent_offset_commit()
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
        var worker = CreateWorker(mediator, consumer);

        await worker.StartAsync(CancellationToken.None);
        await consumer.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.True(state.SuccessfulHandlerCompleted);
        Assert.Empty(consumer.CommittedOffsets);
        Assert.Equal(1, consumer.ConsumeCalls);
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
            handler.HandleAsync((ICatalogEvent)((EventNotification)notification).Event, cancellationToken));
        var worker = CreateWorker(mediator, consumer);

        await worker.StartAsync(CancellationToken.None);
        await consumer.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Empty(consumer.CommittedOffsets);
        Assert.Equal(1, consumer.ConsumeCalls);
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
        var worker = CreateWorker(mediator, consumer);

        await worker.StartAsync(CancellationToken.None);
        await consumer.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Empty(consumer.CommittedOffsets);
        Assert.Equal(1, consumer.ConsumeCalls);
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
        var worker = CreateWorker(mediator, consumer);

        await worker.StartAsync(CancellationToken.None);
        await consumer.Closed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await worker.StopAsync(CancellationToken.None);

        Assert.Empty(consumer.CommittedOffsets);
        Assert.Equal(1, consumer.ConsumeCalls);
    }

    private static KafkaPullServiceWorker CreateWorker(
        IMediator mediator,
        FakeConsumer consumer,
        Action<ConsumerConfig>? captureConfig = null)
    {
        return new KafkaPullServiceWorker(
            CreateOptions(),
            mediator,
            NullLoggerFactory.Instance,
            config =>
            {
                captureConfig?.Invoke(config);
                return consumer.Instance;
            });
    }

    private static IOptions<KafkaPullServiceWorkerOptions> CreateOptions() =>
        Options.Create(new KafkaPullServiceWorkerOptions
        {
            ServiceName = "Catalog.Consumer.Tests",
            BootstrapServers = "unused:9092",
            GroupId = "catalog-consumer-tests",
            Topic = "catalog-projection",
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
                { "event-type", Encoding.UTF8.GetBytes(eventType.FullName!) }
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
