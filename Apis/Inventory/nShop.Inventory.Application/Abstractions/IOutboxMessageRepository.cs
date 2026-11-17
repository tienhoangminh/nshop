using nShop.Core.IntegrationEvent;

namespace nShop.Inventory.Application.Abstractions;

public interface IOutboxMessageRepository
{
    Task AddAsync(IIntegrationEvent integrationEvent, CancellationToken cancellationToken);
}
