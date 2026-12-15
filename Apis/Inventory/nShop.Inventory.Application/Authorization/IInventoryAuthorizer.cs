using nShop.Security.Abstractions;

namespace nShop.Inventory.Application.Authorization;

public interface IInventoryAuthorizer
{
    Task<AuthorizationDecision> AuthorizeAsync(
        RequestExecutionContext context,
        string permission,
        CancellationToken cancellationToken = default);
}
