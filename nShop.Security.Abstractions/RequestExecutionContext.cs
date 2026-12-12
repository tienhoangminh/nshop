namespace nShop.Security.Abstractions;

public abstract record RequestExecutionContext
{
    public ActorIdentity Actor { get; }

    private protected RequestExecutionContext(ActorIdentity actor)
    {
        ArgumentNullException.ThrowIfNull(actor);
        Actor = actor;
    }
}
