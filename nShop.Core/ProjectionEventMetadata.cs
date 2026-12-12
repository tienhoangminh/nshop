namespace nShop.Core;

public sealed record ProjectionEventMetadata(
    Guid EventId,
    string StreamId,
    ulong StreamRevision);
