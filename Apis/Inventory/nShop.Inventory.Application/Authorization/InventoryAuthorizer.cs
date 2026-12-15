using nShop.Security.Abstractions;

namespace nShop.Inventory.Application.Authorization;

internal sealed class InventoryAuthorizer : IInventoryAuthorizer
{
    private readonly IPermissionResolver _resolver;
    private readonly TimeSpan _timeout;
    private readonly int _maxAttempts;

    public InventoryAuthorizer(
        IPermissionResolver resolver,
        InventoryAuthorizationOptions options)
    {
        ArgumentNullException.ThrowIfNull(resolver);
        ArgumentNullException.ThrowIfNull(options);

        if (options.Timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Authorization timeout must be greater than zero.");
        }

        if (options.MaxAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Authorization max attempts must be at least one.");
        }

        _resolver = resolver;
        _timeout = options.Timeout;
        _maxAttempts = options.MaxAttempts;
    }

    public async Task<AuthorizationDecision> AuthorizeAsync(
        RequestExecutionContext context,
        string permission,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(permission);

        cancellationToken.ThrowIfCancellationRequested();

        if (context is not TenantExecutionContext tenantContext)
        {
            return AuthorizationDecision.InvalidContext(permission);
        }

        if (!InventoryPermissions.IsDefined(permission))
        {
            return AuthorizationDecision.Denied(permission);
        }

        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            PermissionResolution? resolution;

            try
            {
                resolution = await _resolver
                    .ResolveAsync(context.Actor, tenantContext.TenantId, cancellationToken)
                    .WaitAsync(_timeout, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                return AuthorizationDecision.Unavailable(permission);
            }

            try
            {
                if (resolution is null)
                {
                    return AuthorizationDecision.Unavailable(permission);
                }

                if (resolution.Status == PermissionResolutionStatus.Resolved)
                {
                    return IsGranted(
                        resolution.Grants,
                        context.Actor,
                        tenantContext.TenantId,
                        permission)
                        ? AuthorizationDecision.Allowed(permission)
                        : AuthorizationDecision.Denied(permission);
                }

                if (resolution.Status == PermissionResolutionStatus.UnavailableTransient &&
                    attempt < _maxAttempts)
                {
                    continue;
                }

                return AuthorizationDecision.Unavailable(permission);
            }
            catch (Exception)
            {
                return AuthorizationDecision.Unavailable(permission);
            }
        }
    }

    private static bool IsGranted(
        IReadOnlyList<InventoryGrant> grants,
        ActorIdentity actor,
        Guid tenantId,
        string permission)
    {
        foreach (var grant in grants)
        {
            if (grant.TenantId == tenantId &&
                grant.Actor == actor &&
                string.Equals(grant.Permission, permission, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
