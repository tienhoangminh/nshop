namespace nShop.Security.Abstractions;

public sealed record SystemExecutionContext
    : RequestExecutionContext
{
    public SystemExecutionContext(ActorIdentity actor)
        : base(actor)
    {
        if (actor.Kind != ActorKind.System)
        {
            throw new ArgumentException(
                "System execution contexts require a system actor.",
                nameof(actor));
        }
    }
}
