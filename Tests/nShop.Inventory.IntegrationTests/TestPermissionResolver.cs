using nShop.Inventory.Application.Authorization;
using nShop.Security.Abstractions;

namespace nShop.Inventory.IntegrationTests;

public sealed class TestPermissionResolver : IPermissionResolver
{
    private readonly IReadOnlyList<InventoryGrant> _grants;
    private readonly bool _unavailable;

    public TestPermissionResolver(IEnumerable<InventoryGrant> grants, bool unavailable = false)
    {
        ArgumentNullException.ThrowIfNull(grants);

        var materialized = grants.ToArray();

        if (Array.Exists(materialized, static grant => grant is null))
        {
            throw new ArgumentException(
                "Configured grants must not contain null entries.",
                nameof(grants));
        }

        _grants = Array.AsReadOnly(materialized);
        _unavailable = unavailable;
    }

    public AuthorizationAuthorityKind AuthorityKind => AuthorizationAuthorityKind.Test;
    public int CallCount { get; private set; }

    public Task<PermissionResolution> ResolveAsync(
        ActorIdentity actor,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CallCount++;

        if (_unavailable)
        {
            return Task.FromResult(PermissionResolution.PermanentFailure());
        }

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
