using System.Text.Json;
using nShop.Core.IntegrationEvent;

namespace nShop.Inventory.Infrastructure.Persistence;

public sealed class OutboxMessage
{
    private OutboxMessage()
    {
    }

    public Guid MessageId { get; private set; }
    public string EventType { get; private set; } = string.Empty;
    public string Payload { get; private set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? PublishedAt { get; private set; }
    public int AttemptCount { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public DateTimeOffset? DeadLetteredAt { get; private set; }
    public string? LastError { get; private set; }
    public Guid? LeaseId { get; private set; }
    public DateTimeOffset? LeaseUntil { get; private set; }

    public static OutboxMessage Create(IIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (integrationEvent is not IntegrationEvent eventWithTimestamp)
        {
            throw new ArgumentException("Outbox messages require an IntegrationEvent implementation.", nameof(integrationEvent));
        }

        var eventType = integrationEvent.GetType();
        return new OutboxMessage
        {
            MessageId = integrationEvent.EventId,
            EventType = eventType.FullName
                         ?? throw new InvalidOperationException("Integration event type has no full name."),
            Payload = JsonSerializer.Serialize(integrationEvent, eventType),
            CreatedAt = new DateTimeOffset(eventWithTimestamp.Timestamp, TimeSpan.Zero)
        };
    }

    public void Claim(Guid leaseId, DateTimeOffset leaseUntil)
    {
        if (PublishedAt is not null || DeadLetteredAt is not null)
        {
            throw new InvalidOperationException("Published or quarantined outbox messages cannot be claimed.");
        }

        LeaseId = leaseId;
        LeaseUntil = leaseUntil;
    }
}
