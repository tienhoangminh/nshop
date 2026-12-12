using MongoDB.Driver;

namespace nShop.Catalog.SyncService.MongoDb;

public static class ProjectionRootCreationClassifier
{
    public static ProjectionRootCreationOutcome ClassifyExistingRoot(
        long projectionRevision,
        Guid? lastEventId,
        Guid incomingEventId)
    {
        if (projectionRevision == -1)
        {
            return ProjectionRootCreationOutcome.LegacyUnknown;
        }
        if (projectionRevision < -1)
        {
            return ProjectionRootCreationOutcome.IntegrityViolation;
        }
        if (projectionRevision == 0)
        {
            return lastEventId is not null &&
                   lastEventId.Value != Guid.Empty &&
                   lastEventId.Value == incomingEventId
                ? ProjectionRootCreationOutcome.Duplicate
                : ProjectionRootCreationOutcome.IntegrityViolation;
        }
        if (projectionRevision > 0)
        {
            return lastEventId is not null && lastEventId.Value != Guid.Empty
                ? ProjectionRootCreationOutcome.Stale
                : ProjectionRootCreationOutcome.IntegrityViolation;
        }
        return ProjectionRootCreationOutcome.IntegrityViolation;
    }
}
