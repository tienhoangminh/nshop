namespace nShop.Catalog.SyncService.MongoDb;

public enum ProjectionRootCreationOutcome
{
    Applied,
    Duplicate,
    Stale,
    LegacyUnknown,
    IntegrityViolation
}

public sealed class ProjectionRootCreationLegacyException : Exception
{
    public ProjectionRootCreationLegacyException(string message)
        : base(message)
    {
    }
}
