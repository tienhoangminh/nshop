using nShop.Catalog.SyncService.MongoDb;

namespace nShop.Catalog.SyncService.Tests.KafkaPullService;

public class ProjectionRootCreationClassifierTests
{
    private static readonly Guid EventId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public void Matching_revision_zero_and_event_id_is_duplicate()
    {
        Assert.Equal(
            ProjectionRootCreationOutcome.Duplicate,
            ProjectionRootCreationClassifier.ClassifyExistingRoot(0, EventId, EventId));
    }

    [Fact]
    public void Revision_zero_with_missing_event_id_is_integrity_violation()
    {
        Assert.Equal(
            ProjectionRootCreationOutcome.IntegrityViolation,
            ProjectionRootCreationClassifier.ClassifyExistingRoot(0, null, EventId));
    }

    [Fact]
    public void Revision_zero_with_conflicting_event_id_is_integrity_violation()
    {
        Assert.Equal(
            ProjectionRootCreationOutcome.IntegrityViolation,
            ProjectionRootCreationClassifier.ClassifyExistingRoot(
                0,
                Guid.Parse("22222222-2222-2222-2222-222222222222"),
                EventId));
    }

    [Fact]
    public void Higher_revision_with_valid_event_id_is_stale()
    {
        Assert.Equal(
            ProjectionRootCreationOutcome.Stale,
            ProjectionRootCreationClassifier.ClassifyExistingRoot(7, EventId, EventId));
    }

    [Fact]
    public void Higher_revision_without_event_id_is_integrity_violation()
    {
        Assert.Equal(
            ProjectionRootCreationOutcome.IntegrityViolation,
            ProjectionRootCreationClassifier.ClassifyExistingRoot(7, null, EventId));
    }

    [Fact]
    public void Legacy_revision_is_legacy_unknown()
    {
        Assert.Equal(
            ProjectionRootCreationOutcome.LegacyUnknown,
            ProjectionRootCreationClassifier.ClassifyExistingRoot(-1, null, EventId));
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(long.MinValue)]
    public void Invalid_negative_revision_is_integrity_violation(long revision)
    {
        Assert.Equal(
            ProjectionRootCreationOutcome.IntegrityViolation,
            ProjectionRootCreationClassifier.ClassifyExistingRoot(revision, EventId, EventId));
    }

    [Fact]
    public void Higher_revision_with_empty_event_id_is_integrity_violation()
    {
        Assert.Equal(
            ProjectionRootCreationOutcome.IntegrityViolation,
            ProjectionRootCreationClassifier.ClassifyExistingRoot(7, Guid.Empty, EventId));
    }
}
