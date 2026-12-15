using nShop.Security.Abstractions;

namespace nShop.Inventory.Application.Authorization;

public interface IPermissionResolver
{
    AuthorizationAuthorityKind AuthorityKind { get; }

    Task<PermissionResolution> ResolveAsync(
        ActorIdentity actor,
        Guid tenantId,
        CancellationToken cancellationToken);
}
