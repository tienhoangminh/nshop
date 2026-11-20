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

        var producer = new CapturingKafkaProducer();
        var options = new EventRelayOptions
        {
            IntegrationGroupName = $"integration-test-{Guid.NewGuid():N}",
            ProjectionGroupName = $"projection-test-{Guid.NewGuid():N}",
            StartFrom = "Start",
            BufferSize = 10,
            MessageTimeoutSeconds = 10
        };

        var integrationHandler = new IntegrationEventRelayHandler(
            producer,
            _mapper,
            DefaultEventTypeNameMapper.Instance,
            "catalog",
            NullLogger<IntegrationEventRelayHandler>.Instance
        );

        var worker = new EventStorePersistentSubscriptionWorker(
            options.IntegrationGroupName,
            persistentClient,
            integrationHandler.HandleEventAsync,
            options,
            NullLogger<EventStorePersistentSubscriptionWorker>.Instance
        );

        // Act 1: Ensure subscription group can be created idempotently
        await worker.EnsureSubscriptionGroupAsync();
        await worker.EnsureSubscriptionGroupAsync(); // Second call must succeed without throwing

        // Act 2: Append a domain event to KurrentDB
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

        var eventData = new EventData(
            Uuid.NewUuid(),
            domainEvent.GetType().FullName!,
            JsonSerializer.SerializeToUtf8Bytes(domainEvent)
        );

        await client.AppendToStreamAsync(streamId, StreamState.NoStream, new[] { eventData });

        // Act 3: Start the worker in background with cancellation after processing
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var workerTask = Task.Run(async () =>
        {
            try
            {
                await worker.RunAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
            }
        });

        // Wait until the message is relayed to the capturing Kafka producer
        var timeout = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < timeout && producer.ProducedMessages.Count == 0)
        {
            await Task.Delay(100);
        }

        cts.Cancel();
        await workerTask;

        // Assert: Kafka message received with correct key and headers
        var relayed = Assert.Single(producer.ProducedMessages);
        Assert.Equal(streamId, relayed.Key);
        Assert.Equal("catalog", producer.LastTopic);

        var payload = JsonSerializer.Deserialize<ProductCreatedIntegrationEvent>(relayed.Value);
        Assert.NotNull(payload);
        Assert.Equal(domainEvent.Name, payload.Name);
    }
}
