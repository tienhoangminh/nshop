using nShop.Security.Abstractions;

namespace nShop.Inventory.Application.Abstractions;

public interface IInventoryActorContext
{
    ActorIdentity? Actor { get; }
}
