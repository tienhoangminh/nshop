using MediatR;
using nShop.Core;

namespace nShop.Infrastructure.KafkaPullService;

public class EventNotification(object @event) : INotification
{
    public object Event { get; } = @event ?? throw new ArgumentNullException(nameof(@event));
    public ProjectionEventMetadata? Metadata { get; }

    public EventNotification(object @event, ProjectionEventMetadata metadata)
        : this(@event)
    {
        Metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
    }
}

public class EventNotification<TEvent>(TEvent @event) : INotification
{
    public TEvent Event { get; } = @event ?? throw new ArgumentNullException(nameof(@event));
}