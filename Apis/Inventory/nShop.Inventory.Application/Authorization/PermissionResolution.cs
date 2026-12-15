namespace nShop.Inventory.Application.Authorization;

public sealed class PermissionResolution
{
    private static readonly IReadOnlyList<InventoryGrant> NoGrants = Array.Empty<InventoryGrant>();

    private PermissionResolution(
        PermissionResolutionStatus status,
        IReadOnlyList<InventoryGrant> grants)
    {
        Status = status;
        Grants = grants;
    }

    public PermissionResolutionStatus Status { get; }
    public IReadOnlyList<InventoryGrant> Grants { get; }
    public bool IsResolved => Status == PermissionResolutionStatus.Resolved;

    public static PermissionResolution Resolved(IEnumerable<InventoryGrant> grants)
    {
        ArgumentNullException.ThrowIfNull(grants);

        var materialized = grants.ToArray();

        if (Array.Exists(materialized, static grant => grant is null))
        {
            throw new ArgumentException(
                "Resolved grants must not contain null entries.",
                nameof(grants));
        }

        return new PermissionResolution(
            PermissionResolutionStatus.Resolved,
            Array.AsReadOnly(materialized));
    }

    public static PermissionResolution TransientFailure() =>
        new(PermissionResolutionStatus.UnavailableTransient, NoGrants);

    public static PermissionResolution PermanentFailure() =>
        new(PermissionResolutionStatus.UnavailablePermanent, NoGrants);

    public static PermissionResolution Invalid() =>
        new(PermissionResolutionStatus.Invalid, NoGrants);
}
