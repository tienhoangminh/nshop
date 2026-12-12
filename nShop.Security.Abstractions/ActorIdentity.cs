namespace nShop.Security.Abstractions;

public sealed record ActorIdentity
{
    public ActorKind Kind { get; }
    public string Subject { get; }

    public ActorIdentity(ActorKind kind, string subject)
    {
        if (!Enum.IsDefined(typeof(ActorKind), kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(subject);

        Kind = kind;
        Subject = subject;
    }
}
