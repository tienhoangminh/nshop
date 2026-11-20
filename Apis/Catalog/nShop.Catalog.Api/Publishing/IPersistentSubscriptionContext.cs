using EventStore.Client;

namespace nShop.Catalog.Api.Publishing;

public interface IPersistentSubscriptionContext
{
    Task AckAsync(ResolvedEvent resolvedEvent);
    Task NackAsync(PersistentSubscriptionNakEventAction action, string reason, ResolvedEvent resolvedEvent);
}

public class EventStorePersistentSubscriptionContext : IPersistentSubscriptionContext
{
    private readonly PersistentSubscription _subscription;

    public EventStorePersistentSubscriptionContext(PersistentSubscription subscription)
    {
        _subscription = subscription ?? throw new ArgumentNullException(nameof(subscription));
    }

    public Task AckAsync(ResolvedEvent resolvedEvent) => _subscription.Ack(resolvedEvent);

    public Task NackAsync(PersistentSubscriptionNakEventAction action, string reason, ResolvedEvent resolvedEvent) =>
        _subscription.Nack(action, reason, resolvedEvent);
}
