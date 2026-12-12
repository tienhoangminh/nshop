using System.Text;
using System.Text.Json;
using AutoMapper;
using Confluent.Kafka;
using EventStore.Client;
using Microsoft.Extensions.Logging.Abstractions;
using nShop.Catalog.Api.AutoMapperProfiles;
using nShop.Catalog.Api.Publishing;
using nShop.Catalog.DomainEvents;
using nShop.Catalog.IntegrationEvents;
using nShop.Core;

namespace nShop.Catalog.IntegrationTests.Relay;

public class CatalogEventRelayTests
{
    private readonly IMapper _mapper;
    private readonly IEventTypeNameMapper _typeNameMapper = DefaultEventTypeNameMapper.Instance;

    public CatalogEventRelayTests()
    {
        var config = new MapperConfiguration(cfg =>
        {
            cfg.AddProfile<Aggregate2IntegrationEventProfile>();
        });
        _mapper = config.CreateMapper();
    }

    [Fact]
    public async Task Integration_relay_preserves_event_uuid_and_uses_stream_id_as_kafka_key()
    {
        // Arrange
        var producer = new CapturingKafkaProducer();
        var handler = new IntegrationEventRelayHandler(
            producer,
            _mapper,
            _typeNameMapper,
            "catalog",
            NullLogger<IntegrationEventRelayHandler>.Instance,
            "catalog-integration"
        );

        var context = new CapturingSubscriptionContext();
        var eventUuid = Guid.NewGuid();
        var aggregateId = Guid.NewGuid();
        var streamId = aggregateId.ToString();

        var domainEvent = new ProductCreatedEvent
        {
            ProductId = aggregateId,
            TenantId = Guid.NewGuid(),
            Name = "Mechanical Keyboard",
            Description = "RGB Wireless",
            Price = 129.99,
            CategoryId = Guid.NewGuid(),
            Slug = "mechanical-keyboard",
            Timestamp = DateTime.UtcNow
        };

        var eventBytes = JsonSerializer.SerializeToUtf8Bytes(domainEvent);
        var resolvedEvent = TestEventHelper.CreateResolvedEvent(streamId, eventUuid, domainEvent.GetType().FullName!, eventBytes);

        // Act
        await handler.HandleEventAsync(context, resolvedEvent, CancellationToken.None);

        // Assert
        Assert.Single(context.AcknowledgedEvents);
        Assert.Empty(context.NackedEvents);

        var message = Assert.Single(producer.ProducedMessages);
        Assert.Equal(streamId, message.Key);
        Assert.Equal("catalog", producer.LastTopic);

        // Check header x-event-id matches original EventStoreDB UUID
        Assert.NotNull(message.Headers);
        Assert.True(message.Headers.TryGetLastBytes("x-event-id", out var idBytes));
        Assert.Equal(eventUuid.ToString(), Encoding.UTF8.GetString(idBytes));

        // Check header event-type
        Assert.True(message.Headers.TryGetLastBytes("event-type", out var typeBytes));
        Assert.Equal(typeof(ProductCreatedIntegrationEvent).FullName, Encoding.UTF8.GetString(typeBytes));

        // Check serialized payload preserved the original event UUID
        using var jsonDoc = JsonDocument.Parse(message.Value);
        Assert.Equal(eventUuid, jsonDoc.RootElement.GetProperty("EventId").GetGuid());
        Assert.Equal(domainEvent.Name, jsonDoc.RootElement.GetProperty("Name").GetString());
    }

    [Fact]
    public async Task Integration_relay_nacks_with_retry_when_kafka_produce_fails()
    {
        // Arrange
        var producer = new CapturingKafkaProducer { ShouldFail = true, FailureReason = "Broker unreachable" };
        var handler = new IntegrationEventRelayHandler(
            producer,
            _mapper,
            _typeNameMapper,
            "catalog",
            NullLogger<IntegrationEventRelayHandler>.Instance,
            "catalog-integration"
        );

        var context = new CapturingSubscriptionContext();
        var eventUuid = Guid.NewGuid();
        var streamId = Guid.NewGuid().ToString();

        var domainEvent = new CategoryCreatedEvent
        {
            CategoryId = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            Name = "Electronics",
            Slug = "electronics",
            Timestamp = DateTime.UtcNow
        };

        var eventBytes = JsonSerializer.SerializeToUtf8Bytes(domainEvent);
        var resolvedEvent = TestEventHelper.CreateResolvedEvent(streamId, eventUuid, domainEvent.GetType().FullName!, eventBytes);

        // Act
        await handler.HandleEventAsync(context, resolvedEvent, CancellationToken.None);

        // Assert - must NOT be acknowledged
        Assert.Empty(context.AcknowledgedEvents);
        var nack = Assert.Single(context.NackedEvents);
        Assert.Equal(PersistentSubscriptionNakEventAction.Retry, nack.Action);
    }

    [Fact]
    public async Task Integration_relay_nacks_with_park_on_poison_deserialization_failure()
    {
        // Arrange
        var producer = new CapturingKafkaProducer();
        var handler = new IntegrationEventRelayHandler(
            producer,
            _mapper,
            _typeNameMapper,
            "catalog",
            NullLogger<IntegrationEventRelayHandler>.Instance,
            "catalog-integration"
        );

        var context = new CapturingSubscriptionContext();
        var eventUuid = Guid.NewGuid();
        var streamId = Guid.NewGuid().ToString();

        // Corrupt invalid JSON bytes
        var corruptBytes = Encoding.UTF8.GetBytes("{ broken json: invalid ]");
        var resolvedEvent = TestEventHelper.CreateResolvedEvent(streamId, eventUuid, typeof(ProductCreatedEvent).FullName!, corruptBytes);

        // Act
        await handler.HandleEventAsync(context, resolvedEvent, CancellationToken.None);

        // Assert - poison event must be parked to avoid infinite retry loop
        Assert.Empty(context.AcknowledgedEvents);
        Assert.Empty(producer.ProducedMessages);
        var nack = Assert.Single(context.NackedEvents);
        Assert.Equal(PersistentSubscriptionNakEventAction.Park, nack.Action);
    }

    [Fact]
    public async Task Integration_relay_acks_and_skips_internal_system_events()
    {
        // Arrange
        var producer = new CapturingKafkaProducer();
        var handler = new IntegrationEventRelayHandler(
            producer,
            _mapper,
            _typeNameMapper,
            "catalog",
            NullLogger<IntegrationEventRelayHandler>.Instance,
            "catalog-integration"
        );

        var context = new CapturingSubscriptionContext();
        var resolvedEvent = TestEventHelper.CreateResolvedEvent("$users", Guid.NewGuid(), "$UserCreated", Encoding.UTF8.GetBytes("{}"));

        // Act
        await handler.HandleEventAsync(context, resolvedEvent, CancellationToken.None);

        // Assert
        Assert.Single(context.AcknowledgedEvents);
        Assert.Empty(context.NackedEvents);
        Assert.Empty(producer.ProducedMessages);
    }

    [Fact]
    public async Task Integration_relay_acks_and_skips_domain_events_not_mapped_to_integration_events()
    {
        // Arrange
        var producer = new CapturingKafkaProducer();
        var handler = new IntegrationEventRelayHandler(
            producer,
            _mapper,
            _typeNameMapper,
            "catalog",
            NullLogger<IntegrationEventRelayHandler>.Instance,
            "catalog-integration"
        );

        var context = new CapturingSubscriptionContext();
        var streamId = Guid.NewGuid().ToString();

        // VariationDimensionAddedEvent is internal to Catalog and intentionally not an integration event
        var domainEvent = new VariationDimensionAddedEvent
        {
            ProductId = Guid.NewGuid(),
            Name = "Color",
            DisplayName = "Color",
            DisplayStyle = VariationDisplayStyles.Color,
            Values = ["Red", "Blue"]
        };

        var eventBytes = JsonSerializer.SerializeToUtf8Bytes(domainEvent);
        var resolvedEvent = TestEventHelper.CreateResolvedEvent(streamId, Guid.NewGuid(), domainEvent.GetType().FullName!, eventBytes);

        // Act
        await handler.HandleEventAsync(context, resolvedEvent, CancellationToken.None);

        // Assert - acknowledged without Kafka publication
        Assert.Single(context.AcknowledgedEvents);
        Assert.Empty(context.NackedEvents);
        Assert.Empty(producer.ProducedMessages);
    }

    [Fact]
    public async Task Integration_relay_parks_unsupported_catalog_event_types()
    {
        var producer = new CapturingKafkaProducer();
        var handler = new IntegrationEventRelayHandler(
            producer,
            _mapper,
            _typeNameMapper,
            "catalog",
            NullLogger<IntegrationEventRelayHandler>.Instance,
            "catalog-integration"
        );
        var context = new CapturingSubscriptionContext();
        var resolvedEvent = TestEventHelper.CreateResolvedEvent(
            Guid.NewGuid().ToString(),
            Guid.NewGuid(),
            "nShop.Catalog.DomainEvents.FutureCatalogEvent",
            Encoding.UTF8.GetBytes("{}"));

        await handler.HandleEventAsync(context, resolvedEvent, CancellationToken.None);

        Assert.Empty(context.AcknowledgedEvents);
        Assert.Empty(producer.ProducedMessages);
        var nack = Assert.Single(context.NackedEvents);
        Assert.Equal(PersistentSubscriptionNakEventAction.Park, nack.Action);
        Assert.Contains("not supported", nack.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Integration_relay_parks_events_with_empty_event_type_metadata()
    {
        var producer = new CapturingKafkaProducer();
        var handler = new IntegrationEventRelayHandler(
            producer,
            _mapper,
            _typeNameMapper,
            "catalog",
            NullLogger<IntegrationEventRelayHandler>.Instance,
            "catalog-integration"
        );
        var context = new CapturingSubscriptionContext();
        var resolvedEvent = TestEventHelper.CreateResolvedEvent(
            Guid.NewGuid().ToString(),
            Guid.NewGuid(),
            string.Empty,
            Encoding.UTF8.GetBytes("{}"));

        await handler.HandleEventAsync(context, resolvedEvent, CancellationToken.None);

        Assert.Empty(context.AcknowledgedEvents);
        var nack = Assert.Single(context.NackedEvents);
        Assert.Equal(PersistentSubscriptionNakEventAction.Park, nack.Action);
        Assert.Contains("metadata is empty", nack.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Integration_relay_acks_unknown_events_owned_by_other_services()
    {
        var producer = new CapturingKafkaProducer();
        var handler = new IntegrationEventRelayHandler(
            producer,
            _mapper,
            _typeNameMapper,
            "catalog",
            NullLogger<IntegrationEventRelayHandler>.Instance,
            "catalog-integration"
        );
        var context = new CapturingSubscriptionContext();
        var resolvedEvent = TestEventHelper.CreateResolvedEvent(
            Guid.NewGuid().ToString(),
            Guid.NewGuid(),
            "nShop.Inventory.DomainEvents.FutureInventoryEvent",
            Encoding.UTF8.GetBytes("{}"));

        await handler.HandleEventAsync(context, resolvedEvent, CancellationToken.None);

        Assert.Single(context.AcknowledgedEvents);
        Assert.Empty(context.NackedEvents);
        Assert.Empty(producer.ProducedMessages);
    }

    [Fact]
    public async Task Projection_relay_publishes_catalog_event_with_stream_id_key_and_headers()
    {
        // Arrange
        var producer = new CapturingKafkaProducer();
        var handler = new ProjectionEventRelayHandler(
            producer,
            _typeNameMapper,
            "catalog-projection",
            NullLogger<ProjectionEventRelayHandler>.Instance,
            "catalog-projection"
        );

        var context = new CapturingSubscriptionContext();
        var eventUuid = Guid.NewGuid();
        var aggregateId = Guid.NewGuid();
        var streamId = aggregateId.ToString();

        var domainEvent = new ProductCreatedEvent
        {
            ProductId = aggregateId,
            TenantId = Guid.NewGuid(),
            Name = "Monitor 4K",
            Description = "Ultra HD IPS",
            Price = 399.99,
            CategoryId = Guid.NewGuid(),
            Slug = "monitor-4k",
            Timestamp = DateTime.UtcNow
        };

        var eventBytes = JsonSerializer.SerializeToUtf8Bytes(domainEvent);
        var resolvedEvent = TestEventHelper.CreateResolvedEvent(streamId, eventUuid, domainEvent.GetType().FullName!, eventBytes, 42);

        // Act
        await handler.HandleEventAsync(context, resolvedEvent, CancellationToken.None);

        // Assert
        Assert.Single(context.AcknowledgedEvents);
        Assert.Empty(context.NackedEvents);

        var message = Assert.Single(producer.ProducedMessages);
        Assert.Equal(streamId, message.Key);
        Assert.Equal("catalog-projection", producer.LastTopic);

        // Headers
        Assert.NotNull(message.Headers);
        Assert.True(message.Headers.TryGetLastBytes("x-event-id", out var idBytes));
        Assert.Equal(eventUuid.ToString(), Encoding.UTF8.GetString(idBytes));

        Assert.True(message.Headers.TryGetLastBytes("event-type", out var typeBytes));
        Assert.Equal(typeof(ProductCreatedEvent).FullName, Encoding.UTF8.GetString(typeBytes));
        Assert.True(message.Headers.TryGetLastBytes("x-stream-id", out var streamIdBytes));
        Assert.Equal(streamId, Encoding.UTF8.GetString(streamIdBytes));
        Assert.True(message.Headers.TryGetLastBytes("x-stream-revision", out var revisionBytes));
        Assert.Equal("42", Encoding.UTF8.GetString(revisionBytes));

        // Value contains exact domain event payload
        var parsed = JsonSerializer.Deserialize<ProductCreatedEvent>(message.Value);
        Assert.NotNull(parsed);
        Assert.Equal(domainEvent.Name, parsed.Name);
    }

    [Fact]
    public async Task Projection_relay_nacks_with_retry_when_kafka_fails()
    {
        // Arrange
        var producer = new CapturingKafkaProducer { ShouldFail = true, FailureReason = "Connection reset" };
        var handler = new ProjectionEventRelayHandler(
            producer,
            _typeNameMapper,
            "catalog-projection",
            NullLogger<ProjectionEventRelayHandler>.Instance,
            "catalog-projection"
        );

        var context = new CapturingSubscriptionContext();
        var domainEvent = new CategoryCreatedEvent
        {
            CategoryId = Guid.NewGuid(),
            TenantId = Guid.NewGuid(),
            Name = "Home Appliances",
            Slug = "home-appliances",
            Timestamp = DateTime.UtcNow
        };

        var eventBytes = JsonSerializer.SerializeToUtf8Bytes(domainEvent);
        var resolvedEvent = TestEventHelper.CreateResolvedEvent(Guid.NewGuid().ToString(), Guid.NewGuid(), domainEvent.GetType().FullName!, eventBytes);

        // Act
        await handler.HandleEventAsync(context, resolvedEvent, CancellationToken.None);

        // Assert
        Assert.Empty(context.AcknowledgedEvents);
        var nack = Assert.Single(context.NackedEvents);
        Assert.Equal(PersistentSubscriptionNakEventAction.Retry, nack.Action);
    }

    [Fact]
    public async Task Projection_relay_nacks_with_park_on_poison_event()
    {
        // Arrange
        var producer = new CapturingKafkaProducer();
        var handler = new ProjectionEventRelayHandler(
            producer,
            _typeNameMapper,
            "catalog-projection",
            NullLogger<ProjectionEventRelayHandler>.Instance,
            "catalog-projection"
        );

        var context = new CapturingSubscriptionContext();
        var corruptBytes = Encoding.UTF8.GetBytes("not valid json");
        var resolvedEvent = TestEventHelper.CreateResolvedEvent(Guid.NewGuid().ToString(), Guid.NewGuid(), typeof(ProductCreatedEvent).FullName!, corruptBytes);

        // Act
        await handler.HandleEventAsync(context, resolvedEvent, CancellationToken.None);

        // Assert
        Assert.Empty(context.AcknowledgedEvents);
        var nack = Assert.Single(context.NackedEvents);
        Assert.Equal(PersistentSubscriptionNakEventAction.Park, nack.Action);
    }

    [Fact]
    public async Task Projection_relay_acks_unknown_events_owned_by_other_services()
    {
        // Arrange
        var producer = new CapturingKafkaProducer();
        var handler = new ProjectionEventRelayHandler(
            producer,
            _typeNameMapper,
            "catalog-projection",
            NullLogger<ProjectionEventRelayHandler>.Instance,
            "catalog-projection"
        );

        var context = new CapturingSubscriptionContext();
        var resolvedEvent = TestEventHelper.CreateResolvedEvent(
            Guid.NewGuid().ToString(),
            Guid.NewGuid(),
            "nShop.Inventory.DomainEvents.FutureInventoryEvent",
            JsonSerializer.SerializeToUtf8Bytes(new { }));

        // Act
        await handler.HandleEventAsync(context, resolvedEvent, CancellationToken.None);

        // Assert
        Assert.Single(context.AcknowledgedEvents);
        Assert.Empty(context.NackedEvents);
        Assert.Empty(producer.ProducedMessages);
    }

    [Fact]
    public async Task Projection_relay_parks_unsupported_catalog_event_types()
    {
        var producer = new CapturingKafkaProducer();
        var handler = new ProjectionEventRelayHandler(
            producer,
            _typeNameMapper,
            "catalog-projection",
            NullLogger<ProjectionEventRelayHandler>.Instance,
            "catalog-projection"
        );
        var context = new CapturingSubscriptionContext();
        var resolvedEvent = TestEventHelper.CreateResolvedEvent(
            Guid.NewGuid().ToString(),
            Guid.NewGuid(),
            "nShop.Catalog.DomainEvents.FutureCatalogEvent",
            Encoding.UTF8.GetBytes("{}"));

        await handler.HandleEventAsync(context, resolvedEvent, CancellationToken.None);

        Assert.Empty(context.AcknowledgedEvents);
        Assert.Empty(producer.ProducedMessages);
        var nack = Assert.Single(context.NackedEvents);
        Assert.Equal(PersistentSubscriptionNakEventAction.Park, nack.Action);
        Assert.Contains("not supported", nack.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Projection_relay_parks_events_with_empty_event_type_metadata()
    {
        var producer = new CapturingKafkaProducer();
        var handler = new ProjectionEventRelayHandler(
            producer,
            _typeNameMapper,
            "catalog-projection",
            NullLogger<ProjectionEventRelayHandler>.Instance,
            "catalog-projection"
        );
        var context = new CapturingSubscriptionContext();
        var resolvedEvent = TestEventHelper.CreateResolvedEvent(
            Guid.NewGuid().ToString(),
            Guid.NewGuid(),
            string.Empty,
            Encoding.UTF8.GetBytes("{}"));

        await handler.HandleEventAsync(context, resolvedEvent, CancellationToken.None);

        Assert.Empty(context.AcknowledgedEvents);
        var nack = Assert.Single(context.NackedEvents);
        Assert.Equal(PersistentSubscriptionNakEventAction.Park, nack.Action);
        Assert.Contains("metadata is empty", nack.Reason, StringComparison.OrdinalIgnoreCase);
    }
}
