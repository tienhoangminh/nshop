using System.Text;
using System.Text.Json;
using System.Globalization;
using Confluent.Kafka;
using EventStore.Client;
using Microsoft.Extensions.Logging;
using nShop.Catalog.DomainEvents;
using nShop.Core;

namespace nShop.Catalog.Api.Publishing;

public class ProjectionEventRelayHandler
{
    private readonly IProducer<string, string> _producer;
    private readonly IEventTypeNameMapper _eventTypeNameMapper;
    private readonly string _topic;
    private readonly string _groupName;
    private readonly ILogger<ProjectionEventRelayHandler> _logger;

    public ProjectionEventRelayHandler(
        IProducer<string, string> producer,
        IEventTypeNameMapper? eventTypeNameMapper,
        string topic,
        ILogger<ProjectionEventRelayHandler> logger,
        string groupName)
    {
        _producer = producer ?? throw new ArgumentNullException(nameof(producer));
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
        var streamRevision = resolvedEvent.Event.EventNumber.ToUInt64();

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

        // 3. Verify it is a Catalog projection event (ICatalogEvent)
        if (!typeof(ICatalogEvent).IsAssignableFrom(clrType))
        {
            await ParkEventAsync(
                context, resolvedEvent, eventUuid, streamId, eventType,
                "Catalog event type does not implement ICatalogEvent.");
            return;
        }

        // 4. Validate payload integrity
        try
        {
            var parsed = JsonSerializer.Deserialize(resolvedEvent.Event.Data.Span, clrType);
            if (parsed == null)
            {
                _logger.LogError(
                    "Poison Catalog projection event in subscription group {GroupName}: deserialized null event {EventId} of type {EventType} from stream {StreamId}. Parking event.",
                    _groupName, eventUuid, eventType, streamId);
                await context.NackAsync(PersistentSubscriptionNakEventAction.Park, "Null event payload", resolvedEvent);
                return;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Poison Catalog projection event in subscription group {GroupName}: failed to deserialize event {EventId} of type {EventType} from stream {StreamId}. Parking event.",
                _groupName, eventUuid, eventType, streamId);
            await context.NackAsync(PersistentSubscriptionNakEventAction.Park, "Deserialization failure", resolvedEvent);
            return;
        }

        // 5. Construct Kafka message
        // Value retains identical domain event JSON format previously emitted by KafkaProjectionBus
        var payloadString = Encoding.UTF8.GetString(resolvedEvent.Event.Data.Span);
        var headers = new Headers
        {
            { "x-event-id", Encoding.UTF8.GetBytes(eventUuid.ToString()) },
            { "x-stream-id", Encoding.UTF8.GetBytes(streamId) },
            { "x-stream-revision", Encoding.UTF8.GetBytes(streamRevision.ToString(CultureInfo.InvariantCulture)) },
            { "event-type", Encoding.UTF8.GetBytes(clrType.FullName!) }
        };

        var message = new Message<string, string>
        {
            Key = streamId,
            Value = payloadString,
            Headers = headers
        };

        // 6. Publish to Kafka and await broker delivery confirmation
        try
        {
            var deliveryReport = await _producer.ProduceAsync(_topic, message, cancellationToken);
            _logger.LogInformation(
                "Successfully relayed projection event {EventType} (ES UUID {EventId}) to topic {Topic} partition {Partition} offset {Offset} for aggregate {StreamId}",
                clrType.Name, eventUuid, _topic, deliveryReport.Partition.Value, deliveryReport.Offset.Value, streamId);

            // Acknowledge ONLY after successful broker delivery
            await context.AckAsync(resolvedEvent);
        }
        catch (ProduceException<string, string> pex)
        {
            _logger.LogError(pex,
                "Kafka delivery failed for projection event {EventId} of stream {StreamId} to topic {Topic} (Error: {Reason}). Retrying EventStoreDB persistent subscription delivery.",
                eventUuid, streamId, _topic, pex.Error.Reason);

            await context.NackAsync(PersistentSubscriptionNakEventAction.Retry, pex.Error.Reason, resolvedEvent);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Unexpected failure publishing projection event {EventId} of stream {StreamId} to Kafka topic {Topic}. Retrying EventStoreDB persistent subscription delivery.",
                eventUuid, streamId, _topic);

            await context.NackAsync(PersistentSubscriptionNakEventAction.Retry, ex.Message, resolvedEvent);
        }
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
}
