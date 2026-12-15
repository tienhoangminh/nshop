using nShop.Security.Abstractions;

namespace nShop.Inventory.Application.Authorization;

public sealed class DevelopmentPermissionResolver : IPermissionResolver
{
    private readonly IReadOnlyList<InventoryGrant> _grants;

    public DevelopmentPermissionResolver(IEnumerable<InventoryGrant>? grants)
    {
        if (grants is null)
        {
            _grants = Array.Empty<InventoryGrant>();
            return;
        }

        var materialized = grants.ToArray();

        if (Array.Exists(materialized, static grant => grant is null))
        {
            throw new ArgumentException(
                "Configured grants must not contain null entries.",
                nameof(grants));
        }

        _grants = Array.AsReadOnly(materialized);
    }

    public AuthorizationAuthorityKind AuthorityKind => AuthorizationAuthorityKind.Development;

    public Task<PermissionResolution> ResolveAsync(
        ActorIdentity actor,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (actor is null || tenantId == Guid.Empty)
        {
            return Task.FromResult(PermissionResolution.Invalid());
        }

        var matches = new List<InventoryGrant>();

        foreach (var grant in _grants)
        {
            if (grant.TenantId == tenantId && grant.Actor == actor)
            {
                matches.Add(grant);
            }
        }

        return Task.FromResult(PermissionResolution.Resolved(matches));
    }
}
