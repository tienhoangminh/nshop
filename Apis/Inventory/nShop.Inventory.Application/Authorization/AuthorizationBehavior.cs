using MediatR;
using nShop.Inventory.Application.Abstractions;
using nShop.Inventory.Application.Outcomes;
using nShop.Security.Abstractions;

namespace nShop.Inventory.Application.Authorization;

internal sealed class AuthorizationBehavior<TRequest, TResponse>
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private readonly IInventoryAuthorizer _authorizer;
    private readonly IInventoryActorContext _actorContext;
    private readonly IInventoryTenantContext _tenantContext;

    public AuthorizationBehavior(
        IInventoryAuthorizer authorizer,
        IInventoryActorContext actorContext,
        IInventoryTenantContext tenantContext)
    {
        _authorizer = authorizer;
        _actorContext = actorContext;
        _tenantContext = tenantContext;
    }

    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!InventoryRequestAuthorizationMap.TryGetPermission(typeof(TRequest), out var permission) ||
            permission is null)
        {
            throw new InvalidOperationException(
                $"No inventory permission is mapped for request type '{typeof(TRequest).FullName}'.");
        }

        var actor = _actorContext.Actor;
        if (actor is null)
        {
            throw new InventoryAuthorizationException(InventoryError.InvalidExecutionContext);
        }

        if (actor.Kind == ActorKind.System)
        {
            throw new InventoryAuthorizationException(InventoryError.PermissionDenied);
        }

        var tenantId = _tenantContext.TenantId;
        if (tenantId == Guid.Empty)
        {
            throw new InventoryAuthorizationException(InventoryError.InvalidTenantContext);
        }

        var context = new TenantExecutionContext(tenantId, actor);
        var decision = await _authorizer
            .AuthorizeAsync(context, permission, cancellationToken)
            .ConfigureAwait(false);

        switch (decision.Outcome)
        {
            case AuthorizationOutcome.Allowed:
                return await next().ConfigureAwait(false);
            case AuthorizationOutcome.Denied:
                throw new InventoryAuthorizationException(InventoryError.PermissionDenied);
            case AuthorizationOutcome.InvalidContext:
                throw new InventoryAuthorizationException(InventoryError.InvalidExecutionContext);
            case AuthorizationOutcome.Unavailable:
                throw new InventoryAuthorizationException(InventoryError.AuthorizationUnavailable);
            default:
                throw new InventoryAuthorizationException(InventoryError.AuthorizationUnavailable);
        }
    }
}
