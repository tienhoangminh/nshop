namespace nShop.Inventory.Application.Authorization;

public sealed record AuthorizationDecision
{
    private AuthorizationDecision(AuthorizationOutcome outcome, string permission)
    {
        Outcome = outcome;
        Permission = permission;
    }

    public AuthorizationOutcome Outcome { get; }
    public string Permission { get; }
    public bool IsAllowed => Outcome == AuthorizationOutcome.Allowed;

    public static AuthorizationDecision Allowed(string permission) =>
        Create(AuthorizationOutcome.Allowed, permission);

    public static AuthorizationDecision Denied(string permission) =>
        Create(AuthorizationOutcome.Denied, permission);

    public static AuthorizationDecision Unavailable(string permission) =>
        Create(AuthorizationOutcome.Unavailable, permission);

    public static AuthorizationDecision InvalidContext(string permission) =>
        Create(AuthorizationOutcome.InvalidContext, permission);

    private static AuthorizationDecision Create(AuthorizationOutcome outcome, string permission)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(permission);
        return new AuthorizationDecision(outcome, permission);
    }
}
