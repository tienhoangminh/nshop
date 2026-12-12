namespace nShop.Security.Abstractions;

public sealed record TenantExecutionContext
    : RequestExecutionContext
{
    public Guid TenantId { get; }

    public TenantExecutionContext(Guid tenantId, ActorIdentity actor)
        : base(actor)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException(
                "Tenant ID must not be empty.",
                nameof(tenantId));
        }

        if (actor.Kind == ActorKind.System)
        {
            throw new ArgumentException(
                "System actors cannot construct tenant execution contexts.",
                nameof(actor));
        }

        TenantId = tenantId;
    }
}
