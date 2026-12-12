using System.Text.Json;
using AutoMapper;
using DotNet.Testcontainers.Containers;
using EventStore.Client;
using Microsoft.Extensions.Logging.Abstractions;
using nShop.Catalog.Api.AutoMapperProfiles;
using nShop.Catalog.Api.Publishing;
using nShop.Catalog.DomainEvents;
using nShop.Catalog.IntegrationEvents;
using nShop.Core;
using Testcontainers.KurrentDb;

namespace nShop.Catalog.IntegrationTests.Relay;

public class PersistentSubscriptionRelayIntegrationTests
{
    private readonly IMapper _mapper;

    public PersistentSubscriptionRelayIntegrationTests()
    {
        var config = new MapperConfiguration(cfg => cfg.AddProfile<Aggregate2IntegrationEventProfile>());
        _mapper = config.CreateMapper();
    }

    [Fact]
    public async Task Should_Create_Subscription_Group_Idempotently_And_Relay_Events_From_Real_KurrentDB()
    {
        // Arrange: Start real KurrentDB container
        await using var container = new KurrentDbBuilder("kurrentplatform/kurrentdb:25.1").Build();
        await container.StartAsync();

        var host = container.Hostname;
        var port = container.GetMappedPublicPort(2113);
        var connectionString = $"esdb://{host}:{port}?tls=false";

        var clientSettings = EventStoreClientSettings.Create(connectionString);
        await using var client = new EventStoreClient(clientSettings);
        await using var persistentClient = new EventStorePersistentSubscriptionsClient(clientSettings);

        var integrationProducer = new CapturingKafkaProducer();
        var projectionProducer = new CapturingKafkaProducer();
        var options = new EventRelayOptions
        {
            IntegrationGroupName = $"integration-test-{Guid.NewGuid():N}",
            ProjectionGroupName = $"projection-test-{Guid.NewGuid():N}",
            IntegrationStartFrom = "Start",
            ProjectionStartFrom = "End",
            BufferSize = 10,
            MessageTimeoutSeconds = 10,
            MaxRetryCount = 10,
            CheckPointAfterSeconds = 1,
            CheckPointLowerBound = 1,
            CheckPointUpperBound = 1
        };

        var integrationHandler = new IntegrationEventRelayHandler(
            integrationProducer,
            _mapper,
            DefaultEventTypeNameMapper.Instance,
            "catalog",
            NullLogger<IntegrationEventRelayHandler>.Instance,
            options.IntegrationGroupName
        );
        var projectionHandler = new ProjectionEventRelayHandler(
            projectionProducer,
            DefaultEventTypeNameMapper.Instance,
            "catalog-projection",
            NullLogger<ProjectionEventRelayHandler>.Instance,
            options.ProjectionGroupName
        );

        var streamId = Guid.NewGuid().ToString();
        var domainEvent = new ProductCreatedEvent
        {
            ProductId = Guid.Parse(streamId),
            TenantId = Guid.NewGuid(),
            Name = "Ergonomic Chair",
            Description = "Lumbar support",
            Price = 249.99,
            CategoryId = Guid.NewGuid(),
            Slug = "ergonomic-chair",
            Timestamp = DateTime.UtcNow
        };
        var eventUuid = Uuid.NewUuid();
        var eventData = new EventData(
            eventUuid,
            domainEvent.GetType().FullName!,
            JsonSerializer.SerializeToUtf8Bytes(domainEvent)
        );
        await client.AppendToStreamAsync(streamId, StreamState.NoStream, new[] { eventData });
        var foreignStreamId = Guid.NewGuid().ToString();
        await client.AppendToStreamAsync(
            foreignStreamId,
            StreamState.NoStream,
            new[]
            {
                new EventData(
                    Uuid.NewUuid(),
                    "nShop.Inventory.DomainEvents.FutureInventoryEvent",
                    JsonSerializer.SerializeToUtf8Bytes(new { }))
            });
        var unsupportedStreamId = Guid.NewGuid().ToString();
        await client.AppendToStreamAsync(
            unsupportedStreamId,
            StreamState.NoStream,
            new[]
            {
                new EventData(
                    Uuid.NewUuid(),
                    "nShop.Catalog.DomainEvents.FutureCatalogEvent",
                    JsonSerializer.SerializeToUtf8Bytes(new { }))
            });

        var worker = new EventStorePersistentSubscriptionWorker(
            options.IntegrationGroupName,
            options.IntegrationStartFrom,
            persistentClient,
            integrationHandler.HandleEventAsync,
            options,
            NullLogger<EventStorePersistentSubscriptionWorker>.Instance
        );

        // Act 1: Ensure subscription group can be created idempotently
        await worker.EnsureSubscriptionGroupAsync();
        await worker.EnsureSubscriptionGroupAsync(); // Second call must succeed without throwing
        var projectionWorker = new EventStorePersistentSubscriptionWorker(
            options.ProjectionGroupName,
            options.ProjectionStartFrom,
            persistentClient,
            projectionHandler.HandleEventAsync,
            options,
            NullLogger<EventStorePersistentSubscriptionWorker>.Instance
        );
        await projectionWorker.EnsureSubscriptionGroupAsync();

        var integrationInfo = await persistentClient.GetInfoToAllAsync(options.IntegrationGroupName);
        var projectionInfo = await persistentClient.GetInfoToAllAsync(options.ProjectionGroupName);
        Assert.Equal(options.MaxRetryCount, integrationInfo.Settings?.MaxRetryCount);
        Assert.Equal(options.MaxRetryCount, projectionInfo.Settings?.MaxRetryCount);

        // The pre-existing event is replayed by Start and excluded by End.
        using (var cts = new CancellationTokenSource())
        {
            var workerTask = Task.Run(async () =>
            {
                await worker.RunAsync(cts.Token);
            });
            var projectionWorkerTask = Task.Run(async () =>
            {
                await projectionWorker.RunAsync(cts.Token);
            });

            var timeout = DateTime.UtcNow.AddSeconds(25);
            PersistentSubscriptionInfo? processingInfo = null;
            while (DateTime.UtcNow < timeout)
            {
                if (integrationProducer.ProducedMessages.Count > 0)
                {
                    processingInfo = await persistentClient.GetInfoToAllAsync(options.IntegrationGroupName);
                    if (processingInfo.Stats.ParkedMessageCount > 0)
                    {
                        break;
                    }
                }

                await Task.Delay(250);
            }

            cts.Cancel();
            await Task.WhenAll(workerTask, projectionWorkerTask);

            Assert.NotNull(processingInfo);
            Assert.True(processingInfo.Stats.ParkedMessageCount >= 1);
            Assert.Empty(projectionProducer.ProducedMessages);
        }

        // The Start group relayed history, while the End group skipped it.
        var relayed = Assert.Single(integrationProducer.ProducedMessages);
        Assert.Equal(streamId, relayed.Key);
        Assert.Equal("catalog", integrationProducer.LastTopic);

        var payload = JsonSerializer.Deserialize<ProductCreatedIntegrationEvent>(relayed.Value);
        Assert.NotNull(payload);
        Assert.Equal(domainEvent.Name, payload.Name);
        Assert.Equal(eventUuid, Uuid.FromGuid(
            JsonDocument.Parse(relayed.Value).RootElement.GetProperty("EventId").GetGuid()));

        var infoBeforeReuse = await persistentClient.GetInfoToAllAsync(options.IntegrationGroupName);
        Assert.Equal(options.MaxRetryCount, infoBeforeReuse.Settings?.MaxRetryCount);
        Assert.True(infoBeforeReuse.Stats.ParkedMessageCount >= 1);

        var changedOptions = new EventRelayOptions
        {
            IntegrationGroupName = options.IntegrationGroupName,
            ProjectionGroupName = options.ProjectionGroupName,
            IntegrationStartFrom = "End",
            ProjectionStartFrom = options.ProjectionStartFrom,
            BufferSize = options.BufferSize,
            MessageTimeoutSeconds = options.MessageTimeoutSeconds,
            MaxRetryCount = 20,
            CheckPointAfterSeconds = options.CheckPointAfterSeconds,
            CheckPointLowerBound = options.CheckPointLowerBound,
            CheckPointUpperBound = options.CheckPointUpperBound
        };
        var workerWithDrift = new EventStorePersistentSubscriptionWorker(
            changedOptions.IntegrationGroupName,
            changedOptions.IntegrationStartFrom,
            persistentClient,
            integrationHandler.HandleEventAsync,
            changedOptions,
            NullLogger<EventStorePersistentSubscriptionWorker>.Instance
        );

        await workerWithDrift.EnsureSubscriptionGroupAsync();

        var infoAfterReuse = await persistentClient.GetInfoToAllAsync(options.IntegrationGroupName);
        Assert.Equal(options.MaxRetryCount, infoAfterReuse.Settings?.MaxRetryCount);
        Assert.Equal(
            infoBeforeReuse.Stats.LastCheckpointedEventPosition,
            infoAfterReuse.Stats.LastCheckpointedEventPosition);

        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            var restartedWorkerTask = workerWithDrift.RunAsync(cts.Token);
            await Task.Delay(TimeSpan.FromSeconds(2));
            cts.Cancel();
            await restartedWorkerTask;
        }

        Assert.Single(integrationProducer.ProducedMessages);
    }
}
