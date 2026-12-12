using nShop.Core;
using nShop.Catalog.Client.Abstractions.Dtos;

namespace nShop.Catalog.SyncService.Tests.KafkaPullService;

public class ProjectionRevisionClassifierTests
{
    private static readonly Guid EventId =
        Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Fact]
    public void Product_dto_defaults_to_unknown_legacy_projection_state()
    {
        var dto = new ProductDto();

        Assert.Equal(-1, dto.ProjectionRevision);
        Assert.Null(dto.LastEventId);
    }

    [Fact]
    public void Category_dto_defaults_to_unknown_legacy_projection_state()
    {
        var dto = new CategoryDto();

        Assert.Equal(-1, dto.ProjectionRevision);
        Assert.Null(dto.LastEventId);
    }

    [Fact]
    public void Revision_zero_is_valid_initial_creation()
    {
        var result = ProjectionRevisionClassifier.Classify(
            0,
            EventId,
            null,
            null,
            ProjectionRootKind.Product,
            ProjectionEventKind.ProductCreated);

        Assert.Equal(ProjectionRevisionStatus.InitialCreation, result.Status);
    }

    [Fact]
    public void Category_revision_zero_requires_category_created_event()
    {
        var valid = ProjectionRevisionClassifier.Classify(
            0,
            EventId,
            null,
            null,
            ProjectionRootKind.Category,
            ProjectionEventKind.CategoryCreated);
        var invalid = ProjectionRevisionClassifier.Classify(
            0,
            EventId,
            null,
            null,
            ProjectionRootKind.Category,
            ProjectionEventKind.ProductCreated);

        Assert.Equal(ProjectionRevisionStatus.InitialCreation, valid.Status);
        Assert.Equal(ProjectionRevisionStatus.IntegrityViolation, invalid.Status);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(42)]
    public void Revision_above_zero_cannot_create_initial_root(ulong revision)
    {
        var result = ProjectionRevisionClassifier.Classify(
            revision,
            EventId,
            null,
            null,
            ProjectionRootKind.Product,
            ProjectionEventKind.ProductCreated);

        Assert.Equal(ProjectionRevisionStatus.IntegrityViolation, result.Status);
    }

    [Fact]
    public void Arbitrary_revision_zero_event_is_not_initial_creation()
    {
        var result = ProjectionRevisionClassifier.Classify(
            0,
            EventId,
            null,
            null,
            ProjectionRootKind.Product,
            ProjectionEventKind.Other);

        Assert.Equal(ProjectionRevisionStatus.IntegrityViolation, result.Status);
    }

    [Fact]
    public void Legacy_minus_one_is_unknown_not_applicable()
    {
        var result = ProjectionRevisionClassifier.Classify(
            0,
            EventId,
            -1,
            null,
            ProjectionRootKind.Product,
            ProjectionEventKind.ProductCreated);

        Assert.Equal(ProjectionRevisionStatus.LegacyUnknown, result.Status);
    }

    [Theory]
    [InlineData(-2)]
    [InlineData(-42)]
    [InlineData(long.MinValue)]
    public void Negative_revision_other_than_minus_one_is_invalid(long currentRevision)
    {
        var result = ProjectionRevisionClassifier.Classify(
            0,
            EventId,
            currentRevision,
            null,
            ProjectionRootKind.Product,
            ProjectionEventKind.ProductCreated);

        Assert.Equal(ProjectionRevisionStatus.InvalidRevision, result.Status);
    }

    [Fact]
    public void Incoming_revision_above_long_max_is_invalid()
    {
        var result = ProjectionRevisionClassifier.Classify(
            (ulong)long.MaxValue + 1,
            EventId,
            0,
            EventId,
            ProjectionRootKind.Product,
            ProjectionEventKind.Other);

        Assert.Equal(ProjectionRevisionStatus.InvalidRevision, result.Status);
    }

    [Fact]
    public void Stale_revision_is_detected()
    {
        var result = ProjectionRevisionClassifier.Classify(
            4,
            EventId,
            5,
            Guid.NewGuid(),
            ProjectionRootKind.Product,
            ProjectionEventKind.Other);

        Assert.Equal(ProjectionRevisionStatus.Stale, result.Status);
    }

    [Fact]
    public void Same_revision_with_matching_event_id_is_duplicate()
    {
        var result = ProjectionRevisionClassifier.Classify(
            5,
            EventId,
            5,
            EventId,
            ProjectionRootKind.Product,
            ProjectionEventKind.Other);

        Assert.Equal(ProjectionRevisionStatus.Duplicate, result.Status);
    }

    [Fact]
    public void Same_revision_with_conflicting_event_id_is_integrity_violation()
    {
        var result = ProjectionRevisionClassifier.Classify(
            5,
            EventId,
            5,
            Guid.Parse("22222222-2222-2222-2222-222222222222"),
            ProjectionRootKind.Product,
            ProjectionEventKind.Other);

        Assert.Equal(ProjectionRevisionStatus.IntegrityViolation, result.Status);
    }

    [Fact]
    public void Same_revision_without_last_event_id_is_integrity_violation()
    {
        var result = ProjectionRevisionClassifier.Classify(
            5,
            EventId,
            5,
            null,
            ProjectionRootKind.Product,
            ProjectionEventKind.Other);

        Assert.Equal(ProjectionRevisionStatus.IntegrityViolation, result.Status);
    }

    [Fact]
    public void Next_revision_is_eligible()
    {
        var result = ProjectionRevisionClassifier.Classify(
            6,
            EventId,
            5,
            Guid.NewGuid(),
            ProjectionRootKind.Category,
            ProjectionEventKind.CategoryCreated);

        Assert.Equal(ProjectionRevisionStatus.Next, result.Status);
    }

    [Fact]
    public void Missing_revision_gap_is_detected()
    {
        var result = ProjectionRevisionClassifier.Classify(
            8,
            EventId,
            5,
            Guid.NewGuid(),
            ProjectionRootKind.Product,
            ProjectionEventKind.Other);

        Assert.Equal(ProjectionRevisionStatus.MissingGap, result.Status);
    }

    [Fact]
    public void Maximum_supported_revision_is_valid()
    {
        var result = ProjectionRevisionClassifier.Classify(
            (ulong)long.MaxValue,
            EventId,
            long.MaxValue - 1,
            Guid.NewGuid(),
            ProjectionRootKind.Product,
            ProjectionEventKind.Other);

        Assert.Equal(ProjectionRevisionStatus.Next, result.Status);
    }

    [Fact]
    public void Maximum_current_revision_does_not_overflow_or_accept_a_larger_revision()
    {
        var result = ProjectionRevisionClassifier.Classify(
            (ulong)long.MaxValue,
            EventId,
            long.MaxValue,
            EventId,
            ProjectionRootKind.Product,
            ProjectionEventKind.Other);

        Assert.Equal(ProjectionRevisionStatus.Duplicate, result.Status);
    }
}
