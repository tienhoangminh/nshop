using nShop.Catalog.DomainEvents;
using nShop.Core;

namespace nShop.Catalog.SyncService.Abstractions;

public interface IReadModelSyncEventHandler
{
    Task HandleAsync(
        ICatalogEvent @event,
        ProjectionEventMetadata metadata,
        CancellationToken cancellationToken = default);
}