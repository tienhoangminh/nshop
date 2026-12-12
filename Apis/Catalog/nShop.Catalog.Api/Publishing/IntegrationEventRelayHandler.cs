using System.Reflection;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using EventStore.Client;
using Microsoft.Extensions.Logging;
using nShop.Catalog.DomainEvents;
using nShop.Catalog.IntegrationEvents;
using nShop.Core;
using nShop.Core.IntegrationEvent;

namespace nShop.Catalog.Api.Publishing;

public class IntegrationEventRelayHandler
{
    private static readonly FieldInfo? EventIdBackingField = typeof(IntegrationEvent)
        .GetField("<EventId>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);

    private readonly IProducer<string, string> _producer;
    private readonly IMapper _mapper;
    private readonly IEventTypeNameMapper _eventTypeNameMapper;
    private readonly string _topic;
    private readonly string _groupName;
    private readonly ILogger<IntegrationEventRelayHandler> _logger;

    public IntegrationEventRelayHandler(
        IProducer<string, string> producer,
        IMapper mapper,
        IEventTypeNameMapper? eventTypeNameMapper,
        string topic,
        ILogger<IntegrationEventRelayHandler> logger,
        string groupName)
    {
        _producer = producer ?? throw new ArgumentNullException(nameof(producer));
        _mapper = mapper ?? throw new ArgumentNullException(nameof(mapper));
        _eventTypeNameMapper = eventTypeNameMapper ?? DefaultEventTypeNameMapper.Instance;
        _topic = topic ?? throw new ArgumentNullException(nameof(topic));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _groupName = groupName ?? throw new ArgumentNullException(nameof(groupName));
    }

    public Task HandleEventAsync(PersistentSubscription subscription, ResolvedEvent resolvedEvent, CancellationToken cancellationToken)
        => HandleEventAsync(new EventStorePersistentSubscriptionContext(subscription), resolvedEvent, cancellationToken);

    public async Task HandleEventAsync(IPersistentSubscriptionContext context, ResolvedEvent resolvedEvent, CancellationToken cancellationToken)
    {
        var streamId = resolvedEvent.Event.EventStreamId;
        var eventType = resolvedEvent.Event.EventType;
        var eventUuid = resolvedEvent.Event.EventId.ToGuid();

        // 1. Skip EventStoreDB internal system events
        if (streamId.StartsWith("$") || eventType.StartsWith("$"))
        {
            await context.AckAsync(resolvedEvent);
            return;
        }

        if (string.IsNullOrWhiteSpace(eventType))
        {
            await ParkEventAsync(
                context, resolvedEvent, eventUuid, streamId, eventType,
                "Event type metadata is empty, so ownership cannot be identified.");
            return;
        }

        // EventStoreDB $all contains events from every service; only Catalog's persisted namespace identifies ownership.
        if (!CatalogEventTypeClassifier.IsCatalogOwned(eventType))
        {
            _logger.LogDebug(
                "Acknowledging unrelated event {EventType} from stream {StreamId} (UUID {EventId}) in subscription group {GroupName}.",
                eventType, streamId, eventUuid, _groupName);
            await context.AckAsync(resolvedEvent);
            return;
        }

        // 2. Resolve Catalog domain event CLR type
        var clrType = _eventTypeNameMapper.ToType(eventType);
        if (clrType == null)
        {
            await ParkEventAsync(
                context, resolvedEvent, eventUuid, streamId, eventType,
                "Catalog event type is not supported by this relay.");
            return;
        }

        if (!typeof(ICatalogEvent).IsAssignableFrom(clrType))
        {
            await ParkEventAsync(
                context, resolvedEvent, eventUuid, streamId, eventType,
                "Catalog event type does not implement ICatalogEvent.");
            return;
        }

        // 3. Deserialize domain event
        object? domainEvent;
        try
        {
            domainEvent = JsonSerializer.Deserialize(resolvedEvent.Event.Data.Span, clrType);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Poison Catalog event in subscription group {GroupName}: failed to deserialize event {EventId} of type {EventType} from stream {StreamId}. Parking event.",
                _groupName, eventUuid, eventType, streamId);
            await context.NackAsync(PersistentSubscriptionNakEventAction.Park, "Deserialization failure", resolvedEvent);
            return;
        }

        if (domainEvent == null)
        {
            _logger.LogError(
                "Poison Catalog event in subscription group {GroupName}: deserialized null event {EventId} of type {EventType} from stream {StreamId}. Parking event.",
                _groupName, eventUuid, eventType, streamId);
            await context.NackAsync(PersistentSubscriptionNakEventAction.Park, "Null event payload", resolvedEvent);
            return;
        }

        // 4. Map to Integration Event
        IIntegrationEvent? integrationEvent;
        try
        {
            integrationEvent = MapDomainEventToIntegrationEvent(domainEvent);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Failed to map Catalog event {EventType} (UUID {EventId}) in subscription group {GroupName} from stream {StreamId}. Parking event.",
                eventType, eventUuid, _groupName, streamId);
            await context.NackAsync(PersistentSubscriptionNakEventAction.Park, "Mapping failure", resolvedEvent);
            return;
        }

        if (integrationEvent == null)
        {
            if (IsIntentionallyNotPublished(domainEvent))
            {
                _logger.LogDebug(
                    "Catalog event {EventType} (UUID {EventId}) in subscription group {GroupName} is intentionally excluded from integration publishing.",
                    eventType, eventUuid, _groupName);
                await context.AckAsync(resolvedEvent);
                return;
            }

            await ParkEventAsync(
                context, resolvedEvent, eventUuid, streamId, eventType,
                "Catalog event has no integration-event mapping or intentional exclusion.");
            return;
        }

        // 5. Preserve original EventStoreDB event UUID
        if (integrationEvent is IntegrationEvent baseIntegrationEvent)
        {
            EventIdBackingField?.SetValue(baseIntegrationEvent, eventUuid);
        }

        // 6. Construct Kafka message with aggregate stream ID as message key
        var payload = JsonSerializer.Serialize(integrationEvent, integrationEvent.GetType());
        var headers = new Headers
        {
            { "x-event-id", Encoding.UTF8.GetBytes(eventUuid.ToString()) },
            { "event-type", Encoding.UTF8.GetBytes(integrationEvent.GetType().FullName!) }
        };

        var message = new Message<string, string>
        {
            Key = streamId,
            Value = payload,
            Headers = headers
        };

        // 7. Publish to Kafka and await broker delivery confirmation
        try
        {
            var deliveryReport = await _producer.ProduceAsync(_topic, message, cancellationToken);
            _logger.LogInformation(
                "Successfully relayed integration event {IntegrationEventType} (ES UUID {EventId}) to topic {Topic} partition {Partition} offset {Offset} for aggregate {StreamId}",
                integrationEvent.GetType().Name, eventUuid, _topic, deliveryReport.Partition.Value, deliveryReport.Offset.Value, streamId);

            // Acknowledge ONLY after successful broker delivery
            await context.AckAsync(resolvedEvent);
        }
        catch (ProduceException<string, string> pex)
        {
            _logger.LogError(pex,
                "Kafka delivery failed for integration event {EventId} of stream {StreamId} to topic {Topic} (Error: {Reason}). Retrying EventStoreDB persistent subscription delivery.",
                eventUuid, streamId, _topic, pex.Error.Reason);

            await context.NackAsync(PersistentSubscriptionNakEventAction.Retry, pex.Error.Reason, resolvedEvent);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Unexpected failure publishing integration event {EventId} of stream {StreamId} to Kafka topic {Topic}. Retrying EventStoreDB persistent subscription delivery.",
                eventUuid, streamId, _topic);

            await context.NackAsync(PersistentSubscriptionNakEventAction.Retry, ex.Message, resolvedEvent);
        }
    }

    public IIntegrationEvent? MapDomainEventToIntegrationEvent(object domainEvent)
    {
        return domainEvent switch
        {
            CategoryCreatedEvent evt => _mapper.Map<CategoryCreatedIntegrationEvent>(evt),
            CategoryUpdatedEvent evt => _mapper.Map<CategoryUpdatedIntegrationEvent>(evt),
            ProductUpdatedEvent evt => _mapper.Map<ProductUpdatedIntegrationEvent>(evt),
            ProductCreatedEvent evt => _mapper.Map<ProductCreatedIntegrationEvent>(evt),
            ProductPublishedEvent evt => _mapper.Map<ProductPublishedIntegrationEvent>(evt),
            ProductUnpublishedEvent evt => _mapper.Map<ProductUnpublishedIntegrationEvent>(evt),
            VariantPriceChangedEvent evt => _mapper.Map<VariantPriceChangedIntegrationEvent>(evt),
            VariantUpdatedEvent evt => _mapper.Map<VariantUpdatedIntegrationEvent>(evt),
            _ => null
        };
    }

    private async Task ParkEventAsync(
        IPersistentSubscriptionContext context,
        ResolvedEvent resolvedEvent,
        Guid eventUuid,
        string streamId,
        string eventType,
        string reason)
    {
        _logger.LogError(
            "Event in subscription group {GroupName} cannot be relayed: event {EventId}, stream {StreamId}, type {EventType}. Reason: {Reason}. Parking event.",
            _groupName, eventUuid, streamId, eventType, reason);
        await context.NackAsync(PersistentSubscriptionNakEventAction.Park, reason, resolvedEvent);
    }

    private static bool IsIntentionallyNotPublished(object domainEvent) =>
        domainEvent is CategoryPublishedEvent or
            CategoryUnpublishedEvent or
            ProductDeletedEvent or
            VariationDimensionAddedEvent or
            VariationDimensionUpdatedEvent or
            VariationDimensionValuesChangedEvent or
            VariantCreatedEvent or
            VariantPublishedEvent or
            VariantUnpublishedEvent;
}
