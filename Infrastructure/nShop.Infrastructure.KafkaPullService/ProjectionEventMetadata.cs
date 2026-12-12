namespace nShop.Infrastructure.KafkaPullService;

public sealed record ProjectionEventMetadata(
    Guid EventId,
    string StreamId,
    ulong StreamRevision);
