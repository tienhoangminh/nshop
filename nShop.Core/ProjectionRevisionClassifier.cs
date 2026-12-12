namespace nShop.Core;

public enum ProjectionRootKind
{
    Product,
    Category
}

public enum ProjectionEventKind
{
    Other,
    ProductCreated,
    CategoryCreated
}

public enum ProjectionRevisionStatus
{
    InvalidRevision,
    LegacyUnknown,
    Stale,
    Duplicate,
    IntegrityViolation,
    InitialCreation,
    Next,
    MissingGap
}

public readonly record struct ProjectionRevisionClassification(
    ProjectionRevisionStatus Status,
    string? Reason = null);

public static class ProjectionRevisionClassifier
{
    public static ProjectionRevisionClassification Classify(
        ulong incomingRevision,
        Guid incomingEventId,
        long? currentRevision,
        Guid? lastEventId,
        ProjectionRootKind rootKind,
        ProjectionEventKind incomingEventKind)
    {
        if (incomingRevision > long.MaxValue)
        {
            return Classification(
                ProjectionRevisionStatus.InvalidRevision,
                "Incoming revision exceeds long.MaxValue.");
        }

        var incoming = (long)incomingRevision;

        if (incoming < 0)
        {
            return Classification(
                ProjectionRevisionStatus.InvalidRevision,
                "Incoming revision cannot be negative.");
        }

        if (currentRevision is null)
        {
            if (incoming != 0)
            {
                return Classification(
                    ProjectionRevisionStatus.IntegrityViolation,
                    "Initial root creation requires revision 0.");
            }

            if (!IsValidInitialEvent(rootKind, incomingEventKind))
            {
                return Classification(
                    ProjectionRevisionStatus.IntegrityViolation,
                    "Initial root creation requires the matching root-created event.");
            }

            return Classification(
                ProjectionRevisionStatus.InitialCreation,
                "No root document exists and the revision-0 create event is eligible.");
        }

        if (currentRevision.Value == -1)
        {
            return Classification(
                ProjectionRevisionStatus.LegacyUnknown,
                "Legacy projection revision is unknown.");
        }

        if (currentRevision.Value < -1)
        {
            return Classification(
                ProjectionRevisionStatus.InvalidRevision,
                "Current projection revision is invalid.");
        }

        if (currentRevision.Value > long.MaxValue)
        {
            return Classification(
                ProjectionRevisionStatus.InvalidRevision,
                "Current projection revision exceeds long.MaxValue.");
        }

        if (incoming < currentRevision.Value)
        {
            return Classification(
                ProjectionRevisionStatus.Stale,
                "Incoming revision is older than the projection revision.");
        }

        if (incoming == currentRevision.Value)
        {
            if (lastEventId is null)
            {
                return Classification(
                    ProjectionRevisionStatus.IntegrityViolation,
                    "A current revision has no LastEventId for identity verification.");
            }

            return lastEventId.Value == incomingEventId
                ? Classification(
                    ProjectionRevisionStatus.Duplicate,
                    "Incoming EventId matches the event at the current revision.")
                : Classification(
                    ProjectionRevisionStatus.IntegrityViolation,
                    "Incoming EventId conflicts with the event at the current revision.");
        }

        if (currentRevision.Value == long.MaxValue)
        {
            return Classification(
                ProjectionRevisionStatus.MissingGap,
                "No revision greater than the maximum supported projection revision is eligible.");
        }

        var nextRevision = currentRevision.Value + 1;
        if (incoming == nextRevision)
        {
            return Classification(
                ProjectionRevisionStatus.Next,
                "Incoming revision is the next projection revision.");
        }

        return Classification(
            ProjectionRevisionStatus.MissingGap,
            "Incoming revision skips one or more projection revisions.");
    }

    private static bool IsValidInitialEvent(
        ProjectionRootKind rootKind,
        ProjectionEventKind incomingEventKind) =>
        rootKind switch
        {
            ProjectionRootKind.Product =>
                incomingEventKind == ProjectionEventKind.ProductCreated,
            ProjectionRootKind.Category =>
                incomingEventKind == ProjectionEventKind.CategoryCreated,
            _ => false
        };

    private static ProjectionRevisionClassification Classification(
        ProjectionRevisionStatus status,
        string reason) =>
        new(status, reason);
}
